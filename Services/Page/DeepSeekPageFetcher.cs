using System.Text.Json;
using RainBot.Models;
using RainBot.Services.Config;

namespace RainBot.Services.Page;

/// <summary>
/// DeepSeek 官方网页抓取接口（POST {Llm.BaseUrl}/v1/tools/fetch，服务端抓取并返回 Markdown 正文）。
/// 作为 open_page / 视频预取「直连读取失败」时的兜底：直连只取静态 HTML 的标题与摘要，
/// 需要登录、靠脚本渲染或被反爬拦截的页面由官方抓取补齐正文。
/// 与对话共用 BaseUrl 与 API Key，按成功请求计费（5 元 / 1000 次）：
/// Page.DeepSeekFetchFallback 控制是否启用，Page.DeepSeekFetchDailyLimit 控制每日调用上限。
/// 文档：https://api-docs.deepseek.com/zh-cn/guides/search
/// </summary>
public sealed class DeepSeekPageFetcher(RuntimeConfig config, IHttpClientFactory clients,
    Services.Storage.Database db, ILogger<DeepSeekPageFetcher> logger)
{
    /// <summary>进 PageResult.Summary 的正文上限（下游按 Page.MaxChars 再截断）</summary>
    private const int MaxContentChars = 4000;

    /// <summary>当日额度用尽时写入的计数哨兵（与用户配置的上限无关）</summary>
    private const int ExhaustedMarker = 1_000_000;

    private const string UsageKey = "deepseek-fetch";

    public bool Enabled => config.Config.Page.DeepSeekFetchFallback;

    /// <summary>抓取成功返回 ok 结果；未启用、无 Key、额度用尽或抓取失败一律返回 null（调用方保留原结果）。</summary>
    public async Task<PageResult?> FetchAsync(Uri url, CancellationToken cancellationToken)
    {
        PageConfig page = config.Config.Page;
        if (!page.DeepSeekFetchFallback) return null;
        var llm = config.Config.Llm;
        string apiKey = llm.ApiKey.Trim();
        if (apiKey.Length == 0)
        {
            logger.LogDebug("未配置 Llm.ApiKey，跳过官方抓取兜底");
            return null;
        }

        string day = DateTime.Now.ToString("yyyy-MM-dd");
        int limit = page.DeepSeekFetchDailyLimit;
        int used = await db.GetSearchUsageAsync(UsageKey, day);
        if (used >= ExhaustedMarker || (limit > 0 && used >= limit))
        {
            logger.LogInformation("官方抓取今日不可用（已用 {Used}，上限 {Limit}），保留直连结果", used, limit);
            return null;
        }

        string endpoint = $"{llm.BaseUrl.TrimEnd('/')}/v1/tools/fetch";
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { url = url.AbsoluteUri }),
                    System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);

            using HttpClient client = clients.CreateClient("search");
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.Config.Search.TimeoutSeconds, 3, 60)));
            using HttpResponseMessage response = await client.SendAsync(request, timeout.Token);
            string body = await response.Content.ReadAsStringAsync(timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                // 401/402 属账号级问题：标记当日不可用，避免每次预取都白跑。
                if ((int)response.StatusCode is 401 or 402)
                {
                    await db.SetSearchUsageAsync(UsageKey, day, ExhaustedMarker);
                }
                logger.LogDebug("官方抓取失败：HTTP {Status}（{Host}），保留直连结果", (int)response.StatusCode, url.IdnHost);
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("content", out JsonElement contentElement)
                || contentElement.ValueKind != JsonValueKind.String)
            {
                logger.LogDebug("官方抓取响应缺少 content（{Host}），保留直连结果", url.IdnHost);
                return null;
            }
            string content = Compact(contentElement.GetString() ?? "");
            if (content.Length == 0) return null;
            string title = root.TryGetProperty("title", out JsonElement titleElement)
                && titleElement.ValueKind == JsonValueKind.String ? (titleElement.GetString() ?? "").Trim() : "";
            if (title.Length > 180) title = title[..180];
            if (content.Length > MaxContentChars) content = content[..MaxContentChars] + "…";

            await db.IncrementSearchUsageAsync(UsageKey, day);
            logger.LogDebug("官方抓取成功：{Host}（{Chars} 字）", url.IdnHost, content.Length);
            return new PageResult("ok", url.AbsoluteUri, "deepseek", title, content);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or JsonException)
        {
            logger.LogDebug("官方抓取异常：{Host} / {ErrorType}", url.IdnHost, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>折叠多余空行，避免 Markdown 的连续空行占满字符预算。</summary>
    private static string Compact(string markdown)
        => System.Text.RegularExpressions.Regex.Replace(markdown, @"\n{3,}", "\n\n").Trim();
}
