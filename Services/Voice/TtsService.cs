using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RainBot.Models;
using RainBot.Services.Config;
using RainBot.Services.Storage;

namespace RainBot.Services.Voice;

/// <summary>语音合成结果：成功时带 WAV 音频字节，失败时带可直接回给模型的说明。</summary>
public sealed record TtsResult(bool Ok, byte[] Audio, string Error = "")
{
    public static TtsResult Success(byte[] audio) => new(true, audio);
    public static TtsResult Fail(string error) => new(false, [], error);
}

/// <summary>
/// 文字转语音（TTS）。
/// - Provider=deepseek（默认）：DeepSeek 官方语音合成 POST {Llm.BaseUrl}/v1/tools/tts，
///   复用对话的 Llm.ApiKey，输出 WAV（24kHz 16bit 单声道），音色 stella（女声）/ tide（男声）。
///   按计费字符收费（每万字符 3 元，限时 5 折），单次最多 10000 字符。
/// - Provider=openai：OpenAI 兼容 POST {Voice.BaseUrl}/audio/speech（OpenAI、硅基流动等），
///   自填 BaseUrl / ApiKey / Model / VoiceName，统一请求 response_format=wav。
/// 每日调用次数由 Voice.DailyLimit 限制（数据库计数键 voice，按本地日期跨天重置）。
/// 文档：https://api-docs.deepseek.com/zh-cn/guides/tts
/// </summary>
public sealed partial class TtsService(RuntimeConfig config, IHttpClientFactory clients, Database db, ILogger<TtsService> logger)
{
    /// <summary>每日计数键（Database 的 search_usage 通用计数表）</summary>
    internal const string UsageKey = "voice";

    /// <summary>QQ 官方二进制直传上限 5MB，留出余量</summary>
    internal const int MaxAudioBytes = 5 * 1024 * 1024;

    /// <summary>单次合成请求超时（秒）</summary>
    private const int RequestTimeoutSeconds = 20;

    public bool Enabled => config.Config.Voice.Enabled;

    public async Task<TtsResult> SynthesizeAsync(string text, CancellationToken ct = default)
    {
        VoiceConfig voice = config.Config.Voice;
        if (!voice.Enabled) return TtsResult.Fail("语音功能未开启（Voice.Enabled=false）。");

        string content = NormalizeText(text);
        if (content.Length == 0) return TtsResult.Fail("朗读文本不能为空。");
        int maxChars = Math.Clamp(voice.MaxChars, 10, 1000);
        if (content.Length > maxChars)
        {
            return TtsResult.Fail($"朗读文本过长（{content.Length} 字），请压缩到 {maxChars} 字以内再试。");
        }

        string day = DateTime.Now.ToString("yyyy-MM-dd");
        int limit = voice.DailyLimit;
        int used = await db.GetSearchUsageAsync(UsageKey, day);
        if (limit > 0 && used >= limit)
        {
            return TtsResult.Fail($"今日语音合成次数已用完（上限 {limit} 次，明天自动重置）。");
        }

        string provider = voice.Provider.Trim().ToLowerInvariant();
        TtsResult result;
        if (provider == "openai")
        {
            result = await SynthesizeOpenAiAsync(voice, content, ct);
        }
        else
        {
            if (provider is not ("deepseek" or "deepseek-tts")) logger.LogWarning("未知的 TTS 后端 {Provider}，回退 deepseek", provider);
            result = await SynthesizeDeepSeekAsync(voice, content, ct);
        }
        if (result.Ok)
        {
            await db.IncrementSearchUsageAsync(UsageKey, day);
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug("语音合成成功：backend={Provider} chars={Chars} bytes={Bytes} 今日第 {Now} 次（上限 {Limit}）",
                    provider, content.Length, result.Audio.Length, used + 1, limit);
            }
        }
        return result;
    }

    // ---------- DeepSeek 官方 TTS ----------

    private async Task<TtsResult> SynthesizeDeepSeekAsync(VoiceConfig voice, string content, CancellationToken ct)
    {
        LlmConfig llm = config.Config.Llm;
        string apiKey = llm.ApiKey.Trim();
        if (apiKey.Length == 0) return TtsResult.Fail("未配置 Llm.ApiKey（DeepSeek 语音合成与对话共用同一个 Key）。");
        if (!Uri.TryCreate($"{llm.BaseUrl.TrimEnd('/')}/v1/tools/tts", UriKind.Absolute, out Uri? endpoint))
        {
            return TtsResult.Fail("Llm.BaseUrl 不是合法的接口地址。");
        }

        string body = JsonSerializer.Serialize(new
        {
            text = content,
            voice_id = ResolveDeepSeekVoice(voice.DeepSeekVoice),
            format = "wav",
            filter_markdown = true
        });
        return await SendAsync(endpoint, apiKey, body, "DeepSeek", ct);
    }

    /// <summary>音色归一：只接受 stella / tide，其余（含中文描述「男声」）按关键词映射，默认 stella。</summary>
    internal static string ResolveDeepSeekVoice(string? value)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        if (v == "tide" || v.Contains("男")) return "tide";
        return "stella";
    }

    // ---------- OpenAI 兼容 TTS ----------

    private async Task<TtsResult> SynthesizeOpenAiAsync(VoiceConfig voice, string content, CancellationToken ct)
    {
        string apiKey = voice.ApiKey.Trim();
        if (apiKey.Length == 0) return TtsResult.Fail("未配置 Voice.ApiKey（Provider=openai 时需要填写兼容接口的 Key）。");
        string baseUrl = voice.BaseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate($"{baseUrl}/audio/speech", UriKind.Absolute, out Uri? endpoint)
            || endpoint.Scheme is not ("http" or "https"))
        {
            return TtsResult.Fail("Voice.BaseUrl 不是合法的 HTTP(S) 接口地址（示例：https://api.openai.com/v1）。");
        }

        string body = JsonSerializer.Serialize(new
        {
            model = voice.Model.Trim(),
            input = content,
            voice = voice.VoiceName.Trim(),
            response_format = "wav"
        });
        return await SendAsync(endpoint, apiKey, body, "OpenAI 兼容", ct);
    }

    // ---------- 公共 HTTP 与错误处理 ----------

    private async Task<TtsResult> SendAsync(Uri endpoint, string apiKey, string jsonBody, string backend, CancellationToken ct)
    {
        using HttpClient client = clients.CreateClient("voice");
        using HttpRequestMessage request = new(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.ParseAdd("audio/wav, audio/*;q=0.9");

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(RequestTimeoutSeconds));
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                string errorBody = await response.Content.ReadAsStringAsync(timeout.Token);
                logger.LogWarning("语音合成失败：backend={Backend} status={Status} hint={Hint}", backend, (int)response.StatusCode, ErrorHint(errorBody));
                return TtsResult.Fail(DescribeFailure(backend, (int)response.StatusCode, errorBody));
            }
            if (response.Content.Headers.ContentLength > MaxAudioBytes)
            {
                return TtsResult.Fail("语音过长（音频超过 5MB），请缩短文本。");
            }
            using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using MemoryStream buffer = new();
            byte[] chunk = new byte[16384];
            while (true)
            {
                int read = await stream.ReadAsync(chunk, timeout.Token);
                if (read == 0) break;
                if (buffer.Length + read > MaxAudioBytes) return TtsResult.Fail("语音过长（音频超过 5MB），请缩短文本。");
                buffer.Write(chunk, 0, read);
            }
            if (buffer.Length == 0) return TtsResult.Fail("语音合成返回了空音频，请稍后重试。");
            return TtsResult.Success(buffer.ToArray());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("语音合成超时：backend={Backend} 超过 {Seconds}s", backend, RequestTimeoutSeconds);
            return TtsResult.Fail($"语音合成超时（{RequestTimeoutSeconds} 秒），请稍后重试。");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "语音合成网络失败：backend={Backend}", backend);
            return TtsResult.Fail($"语音合成连接失败：{ex.Message}");
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "语音合成读取中断：backend={Backend}", backend);
            return TtsResult.Fail("语音合成读取中断，请稍后重试。");
        }
    }

    /// <summary>把后端错误翻译成模型能理解、用户不会误解的短句。</summary>
    internal static string DescribeFailure(string backend, int status, string errorBody)
    {
        string detail = ExtractErrorMessage(errorBody);
        return status switch
        {
            400 when errorBody.Contains("Content Exists Risk", StringComparison.OrdinalIgnoreCase)
                => $"{backend} 语音合成拒绝了这段文本（内容审核未通过），请换一种说法或改发文字。",
            400 => $"{backend} 语音合成请求被拒绝：{detail}",
            401 or 403 => $"{backend} 语音合成鉴权失败（API Key 无效或未授权，请检查 KEY 配置）。",
            402 => $"{backend} 账号余额不足，语音合成暂不可用。",
            429 => $"{backend} 语音合成请求过多（并发或频率超限），请稍后重试。",
            503 => $"{backend} 语音合成服务繁忙，请稍后重试。",
            504 => $"{backend} 语音合成超时，请稍后重试。",
            >= 500 => $"{backend} 语音合成服务异常（HTTP {status}），请稍后重试。",
            _ => $"{backend} 语音合成失败（HTTP {status}）：{detail}"
        };
    }

    private static string ErrorHint(string errorBody) => ExtractErrorMessage(errorBody);

    /// <summary>尽量从 OpenAI 兼容错误体 {"error":{"message":"..."}} 中取 message，取不到就截取原文。</summary>
    private static string ExtractErrorMessage(string body)
    {
        string text = body.Trim();
        if (text.Length == 0) return "无响应内容";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out JsonElement error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out JsonElement message)
                && message.ValueKind == JsonValueKind.String)
            {
                string value = message.GetString() ?? "";
                if (value.Length > 0) return value.Length > 120 ? value[..120] : value;
            }
        }
        catch (JsonException) { }
        return text.Length > 120 ? text[..120] : text;
    }

    /// <summary>朗读前清理：折叠空白、去掉代码块围栏与常见 Markdown 记号，避免把符号念出来。</summary>
    internal static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string value = CodeFence().Replace(text, " ");
        value = MarkdownMarkers().Replace(value, "");
        value = Whitespace().Replace(value, " ").Trim();
        return value;
    }

    [GeneratedRegex(@"```[\s\S]*?```", RegexOptions.None, 100)] private static partial Regex CodeFence();
    [GeneratedRegex(@"[*_`~#>]+", RegexOptions.None, 100)] private static partial Regex MarkdownMarkers();
    [GeneratedRegex(@"\s+", RegexOptions.None, 100)] private static partial Regex Whitespace();
}
