using System.Text;
using System.Text.Json;
using RainBot.Services.Config;

namespace RainBot.Services.Search;

/// <summary>
/// DeepSeek 官方网页搜索接口（POST {Llm.BaseUrl}/v1/tools/search，自研搜索引擎）。
/// 与对话共用同一 BaseUrl 与 API Key，无需额外申请；返回结构化结果（title/url/snippet/summary/rerank_score）。
/// 按成功请求计费（5 元 / 1000 次，失败与空结果不计费），每日上限由 Search.DeepSeekDailyLimit 控制，
/// 额度用尽、鉴权失败或网络异常时由 ConfiguredSearchProvider 回退 bing。
/// 文档：https://api-docs.deepseek.com/zh-cn/guides/search
/// </summary>
public class DeepSeekSearchProvider(RuntimeConfig config, IHttpClientFactory httpClientFactory, ILogger<DeepSeekSearchProvider> logger) : ISearchProvider
{
    private readonly RuntimeConfig _config = config;
    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
    private readonly ILogger<DeepSeekSearchProvider> _logger = logger;

    public string Name => "deepseek";

    /// <summary>query 字段上限（官方限制 1~128 个 Unicode 字符）</summary>
    private const int MaxQueryChars = 128;

    public async Task<List<SearchResult>> SearchAsync(string query, int count, CancellationToken ct = default)
    {
        var llm = _config.Config.Llm;
        string apiKey = llm.ApiKey.Trim();
        if (apiKey.Length == 0)
        {
            throw new InvalidOperationException("未配置 Llm.ApiKey（DeepSeek 搜索与对话共用同一个 Key）");
        }
        string endpoint = $"{llm.BaseUrl.TrimEnd('/')}/v1/tools/search";

        // need_content 固定 false：正文按请求计费不划算，模型读摘要即可；需要正文时另走 open_page。
        string body = JsonSerializer.Serialize(new
        {
            query = ClampQuery(query),
            count = Math.Clamp(count, 1, 50),
            need_content = false
        });
        string json = await SearchHttp.PostJsonAsync(_config, _httpClientFactory, _logger, Name, endpoint, body, apiKey, ct);

        List<SearchResult> results = [];
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
            {
                SearchHttp.LogEmptyParse(_logger, Name, json, "响应 JSON 里没有 results 数组");
                return results;
            }
            foreach (JsonElement item in items.EnumerateArray())
            {
                if (results.Count >= count)
                {
                    break;
                }
                string title = String(item, "title");
                string link = String(item, "url");
                if (title.Length == 0 || link.Length == 0)
                {
                    continue;
                }
                // summary（600~800 字）比 snippet（100~200 字）更适合给模型读，缺失时退回 snippet。
                string summary = String(item, "summary");
                string snippet = summary.Length > 0 ? summary : String(item, "snippet");
                results.Add(new SearchResult { Title = title, Url = link, Snippet = snippet });
            }
        }
        catch (JsonException ex)
        {
            SearchHttp.LogEmptyParse(_logger, Name, json, $"响应不是合法 JSON：{ex.Message}");
            return results;
        }
        if (results.Count == 0)
        {
            SearchHttp.LogEmptyParse(_logger, Name, json, "JSON 合法但 results 为空");
        }
        else if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("deepseek 返回 {Count} 条结果（query={Query}）", results.Count, query);
        }
        return results;
    }

    private static string String(JsonElement item, string key)
        => item.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>按 Unicode 字符（Rune）截断到 128，避免把代理对切成半个字符。</summary>
    internal static string ClampQuery(string query)
    {
        string trimmed = query.Trim();
        int length = 0;
        StringBuilder builder = new();
        foreach (Rune rune in trimmed.EnumerateRunes())
        {
            if (length++ >= MaxQueryChars)
            {
                break;
            }
            builder.Append(rune.ToString());
        }
        return builder.ToString();
    }
}
