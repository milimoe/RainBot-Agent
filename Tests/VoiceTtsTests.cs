using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RainBot.Services.Config;
using RainBot.Services.Storage;
using RainBot.Services.Voice;
using Xunit;

namespace RainBot.Tests;

/// <summary>
/// 语音合成（TtsService）：
/// DeepSeek 官方 /v1/tools/tts（复用 Llm.ApiKey、stella/tide 音色）与 OpenAI 兼容 /audio/speech，
/// 覆盖请求体、错误翻译、文本长度、每日次数上限与开关。
/// </summary>
public class VoiceTtsTests
{
    private static readonly byte[] Wav = [0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4];
    private static string Today => DateTime.Now.ToString("yyyy-MM-dd");

    private static TtsService TtsOf(ServiceProvider sp) => new(
        sp.GetRequiredService<RuntimeConfig>(),
        sp.GetRequiredService<IHttpClientFactory>(),
        sp.GetRequiredService<Database>(),
        NullLogger<TtsService>.Instance);

    private static HttpResponseMessage Audio(byte[]? bytes = null)
    {
        ByteArrayContent content = new(bytes ?? Wav);
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    [Fact]
    public async Task DeepSeek_默认合成并计数()
    {
        string url = "", auth = "", body = "";
        ServiceProvider sp = await TestHost.BuildReadyAsync(req =>
        {
            url = req.RequestUri!.AbsoluteUri;
            auth = req.Headers.Authorization?.ToString() ?? "";
            body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return Audio();
        });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Llm.ApiKey = "sk-test-key";

        TtsResult result = await TtsOf(sp).SynthesizeAsync("你好呀，今天天气不错");

        Assert.True(result.Ok);
        Assert.Equal(Wav, result.Audio);
        Assert.Equal("https://api.deepseek.com/v1/tools/tts", url);
        Assert.Equal("Bearer sk-test-key", auth);
        Assert.Contains("\"voice_id\":\"stella\"", body);
        Assert.Contains("\"format\":\"wav\"", body);
        Assert.Contains("\"filter_markdown\":true", body);
        Assert.Equal(1, await sp.GetRequiredService<Database>().GetSearchUsageAsync("voice", Today));
    }

    [Theory]
    [InlineData("stella", "stella")]
    [InlineData("tide", "tide")]
    [InlineData("男声", "tide")]
    [InlineData("", "stella")]
    [InlineData("女声", "stella")]
    [InlineData("bogus", "stella")]
    public void DeepSeek_音色归一(string configured, string expected)
        => Assert.Equal(expected, TtsService.ResolveDeepSeekVoice(configured));

    [Fact]
    public async Task DeepSeek_内容审核拒绝_返回明确说明且不计数()
    {
        ServiceProvider sp = await TestHost.BuildReadyAsync(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":{"message":"Content Exists Risk","type":"invalid_request_error","param":null}}""", Encoding.UTF8, "application/json")
        });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Llm.ApiKey = "sk-test-key";

        TtsResult result = await TtsOf(sp).SynthesizeAsync("违规文本");

        Assert.False(result.Ok);
        Assert.Contains("审核", result.Error);
        Assert.Equal(0, await sp.GetRequiredService<Database>().GetSearchUsageAsync("voice", Today));
    }

    [Fact]
    public async Task DeepSeek_429并发超限_提示稍后重试()
    {
        ServiceProvider sp = await TestHost.BuildReadyAsync(_ => new HttpResponseMessage((HttpStatusCode)429)
        {
            Content = new StringContent("""{"error":{"message":"too many concurrent requests"}}""", Encoding.UTF8, "application/json")
        });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Llm.ApiKey = "sk-test-key";

        TtsResult result = await TtsOf(sp).SynthesizeAsync("你好");

        Assert.False(result.Ok);
        Assert.Contains("稍后重试", result.Error);
    }

    [Fact]
    public async Task OpenAI兼容_按配置的基址模型音色请求()
    {
        string url = "", auth = "", body = "";
        ServiceProvider sp = await TestHost.BuildReadyAsync(req =>
        {
            url = req.RequestUri!.AbsoluteUri;
            auth = req.Headers.Authorization?.ToString() ?? "";
            body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return Audio();
        });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Voice.Provider = "openai";
        config.Config.Voice.BaseUrl = "https://api.siliconflow.cn/v1/";
        config.Config.Voice.ApiKey = "sk-sf";
        config.Config.Voice.Model = "FunAudioLLM/CosyVoice2-0.5B";
        config.Config.Voice.VoiceName = "FunAudioLLM/CosyVoice2-0.5B:alex";

        TtsResult result = await TtsOf(sp).SynthesizeAsync("晚上好");

        Assert.True(result.Ok);
        Assert.Equal("https://api.siliconflow.cn/v1/audio/speech", url);
        Assert.Equal("Bearer sk-sf", auth);
        Assert.Contains("\"model\":\"FunAudioLLM/CosyVoice2-0.5B\"", body);
        Assert.Contains("\"voice\":\"FunAudioLLM/CosyVoice2-0.5B:alex\"", body);
        Assert.Contains("\"response_format\":\"wav\"", body);
        Assert.Contains("\\u665A\\u4E0A\\u597D", body); // 「晚上好」被默认转义
    }

    [Fact]
    public async Task OpenAI兼容_缺Key不请求()
    {
        int calls = 0;
        ServiceProvider sp = await TestHost.BuildReadyAsync(_ => { calls++; return Audio(); });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Voice.Provider = "openai";
        config.Config.Voice.ApiKey = "";

        TtsResult result = await TtsOf(sp).SynthesizeAsync("你好");

        Assert.False(result.Ok);
        Assert.Contains("Voice.ApiKey", result.Error);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task 文本过长_返回错误不请求()
    {
        int calls = 0;
        ServiceProvider sp = await TestHost.BuildReadyAsync(_ => { calls++; return Audio(); });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Voice.MaxChars = 20;
        config.Config.Llm.ApiKey = "sk-test-key";

        TtsResult result = await TtsOf(sp).SynthesizeAsync(new string('雨', 30));

        Assert.False(result.Ok);
        Assert.Contains("过长", result.Error);
        Assert.Contains("20", result.Error);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task 每日上限用尽_不请求()
    {
        int calls = 0;
        ServiceProvider sp = await TestHost.BuildReadyAsync(_ => { calls++; return Audio(); });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Voice.DailyLimit = 2;
        config.Config.Llm.ApiKey = "sk-test-key";
        await sp.GetRequiredService<Database>().SetSearchUsageAsync("voice", Today, 2);

        TtsResult result = await TtsOf(sp).SynthesizeAsync("你好");

        Assert.False(result.Ok);
        Assert.Contains("用完", result.Error);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task 开关关闭_直接报错不请求()
    {
        int calls = 0;
        ServiceProvider sp = await TestHost.BuildReadyAsync(_ => { calls++; return Audio(); });

        TtsResult result = await TtsOf(sp).SynthesizeAsync("你好");

        Assert.False(result.Ok);
        Assert.Contains("未开启", result.Error);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task 超过5MB音频_拒收()
    {
        ServiceProvider sp = await TestHost.BuildReadyAsync(_ => Audio(new byte[TtsService.MaxAudioBytes + 1]));
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Llm.ApiKey = "sk-test-key";

        TtsResult result = await TtsOf(sp).SynthesizeAsync("你好");

        Assert.False(result.Ok);
        Assert.Contains("5MB", result.Error);
        Assert.Equal(0, await sp.GetRequiredService<Database>().GetSearchUsageAsync("voice", Today));
    }

    [Theory]
    [InlineData("**你好**\n\n世界", "你好 世界")]
    [InlineData("看这个 ```csharp\nvar x = 1;\n``` 代码", "看这个 代码")]
    [InlineData("> 引用一句\r\n# 标题", "引用一句 标题")]
    [InlineData("   ", "")]
    public void 朗读前清理Markdown与空白(string input, string expected)
        => Assert.Equal(expected, TtsService.NormalizeText(input));
}
