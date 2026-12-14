using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RainBot.Services.Config;
using RainBot.Services.Page;
using RainBot.Services.Storage;
using Xunit;

namespace RainBot.Tests;

/// <summary>
/// 官方抓取兜底（POST /v1/tools/fetch）：仅在直连读取失败且开关打开时启用，
/// 复用 Llm.ApiKey，按成功请求计数并受每日上限约束，失败时保留直连的失败结果。
/// </summary>
public class DeepSeekFetchTests
{
    private const string ArticleUrl = "https://news.example.com/article";
    private const string FetchJson = """{"title":"需要脚本渲染的文章","content":"# 标题\n\n第一段正文。\n\n\n\n第二段正文。"}""";

    private static string Today => DateTime.Now.ToString("yyyy-MM-dd");

    /// <summary>用假 HTTP 客户端装配 PageService（打开了官方抓取兜底）</summary>
    private static PageService Service(ServiceProvider provider, Func<HttpRequestMessage, HttpResponseMessage> responder,
        out List<string> hosts)
    {
        List<string> seen = [];
        hosts = seen;
        RuntimeConfig config = provider.GetRequiredService<RuntimeConfig>();
        FakeHttpClientFactory clients = new(request =>
        {
            seen.Add(request.RequestUri!.Host + request.RequestUri.AbsolutePath);
            return responder(request);
        });
        DeepSeekPageFetcher fetcher = new(config, clients, provider.GetRequiredService<Database>(), NullLogger<DeepSeekPageFetcher>.Instance);
        return new PageService(new PageReaderHttp(clients), new SiteReaderRegistry([], new OpenGraphReader()),
            config, NullLogger<PageService>.Instance, fetcher);
    }

    private static HttpResponseMessage Failed() => new(HttpStatusCode.InternalServerError) { Content = new StringContent("blocked") };

    [Fact]
    public async Task 直连失败时用官方抓取补正文()
    {
        using ServiceProvider provider = await TestHost.BuildReadyAsync();
        RuntimeConfig config = provider.GetRequiredService<RuntimeConfig>();
        config.Config.Page.DeepSeekFetchFallback = true;
        config.Config.Llm.ApiKey = "sk-test-key";
        List<string> auth = [];
        List<string> bodies = [];
        using PageService pages = Service(provider, request =>
        {
            if (request.RequestUri!.Host == "api.deepseek.com")
            {
                auth.Add(request.Headers.Authorization?.ToString() ?? "");
                bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(FetchJson, Encoding.UTF8, "application/json") };
            }
            return Failed();
        }, out List<string> hosts);

        PageResult result = await pages.ReadAsync(ArticleUrl);

        Assert.Equal("ok", result.Status);
        Assert.Equal("deepseek", result.Reader);
        Assert.Equal("需要脚本渲染的文章", result.Title);
        Assert.Contains("第一段正文", result.Summary);
        Assert.DoesNotContain("\n\n\n", result.Summary); // 连续空行已折叠
        Assert.Equal("Bearer sk-test-key", Assert.Single(auth));
        Assert.Contains("/v1/tools/fetch", hosts[^1]);
        Assert.Contains("news.example.com", Assert.Single(bodies)); // 抓的是目标地址
        Assert.Equal(1, await provider.GetRequiredService<Database>().GetSearchUsageAsync("deepseek-fetch", Today));
    }

    [Fact]
    public async Task 官方抓取正文超长时按上限截断()
    {
        using ServiceProvider provider = await TestHost.BuildReadyAsync();
        RuntimeConfig config = provider.GetRequiredService<RuntimeConfig>();
        config.Config.Page.DeepSeekFetchFallback = true;
        config.Config.Llm.ApiKey = "sk-test-key";
        string longJson = System.Text.Json.JsonSerializer.Serialize(new { title = "长文", content = new string('雨', 5000) });
        using PageService pages = Service(provider, request => request.RequestUri!.Host == "api.deepseek.com"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(longJson, Encoding.UTF8, "application/json") }
            : Failed(), out _);

        PageResult result = await pages.ReadAsync(ArticleUrl);

        Assert.Equal("ok", result.Status);
        Assert.Equal(4001, result.Summary.Length); // 4000 字 + 省略号
        Assert.EndsWith("…", result.Summary);
    }

    [Fact]
    public async Task 开关关闭时不调用官方抓取()
    {
        using ServiceProvider provider = await TestHost.BuildReadyAsync();
        provider.GetRequiredService<RuntimeConfig>().Config.Llm.ApiKey = "sk-test-key";
        using PageService pages = Service(provider, _ => Failed(), out List<string> hosts);

        PageResult result = await pages.ReadAsync(ArticleUrl);

        Assert.Equal("unavailable", result.Status);
        Assert.DoesNotContain(hosts, host => host.Contains("api.deepseek.com"));
    }

    [Fact]
    public async Task 达到每日上限后不再调用官方抓取()
    {
        using ServiceProvider provider = await TestHost.BuildReadyAsync();
        RuntimeConfig config = provider.GetRequiredService<RuntimeConfig>();
        config.Config.Page.DeepSeekFetchFallback = true;
        config.Config.Page.DeepSeekFetchDailyLimit = 1;
        config.Config.Llm.ApiKey = "sk-test-key";
        await provider.GetRequiredService<Database>().SetSearchUsageAsync("deepseek-fetch", Today, 1);
        using PageService pages = Service(provider, _ => Failed(), out List<string> hosts);

        PageResult result = await pages.ReadAsync(ArticleUrl);

        Assert.Equal("unavailable", result.Status);
        Assert.DoesNotContain(hosts, host => host.Contains("api.deepseek.com"));
    }

    [Fact]
    public async Task 官方抓取失败时保留直连失败结果()
    {
        using ServiceProvider provider = await TestHost.BuildReadyAsync();
        RuntimeConfig config = provider.GetRequiredService<RuntimeConfig>();
        config.Config.Page.DeepSeekFetchFallback = true;
        config.Config.Llm.ApiKey = "sk-test-key";
        using PageService pages = Service(provider, request => request.RequestUri!.Host == "api.deepseek.com"
            ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"message":"fetch failed"}}""", Encoding.UTF8, "application/json") }
            : Failed(), out List<string> hosts);

        PageResult result = await pages.ReadAsync(ArticleUrl);

        Assert.Equal("unavailable", result.Status);
        Assert.Contains("HTTP 500", result.Error);                                  // 仍是直连失败原因
        Assert.Contains(hosts, host => host.Contains("/v1/tools/fetch"));           // 兜底确实尝试过
    }

    [Fact]
    public async Task 策略拦截的站点不走官方抓取()
    {
        using ServiceProvider provider = await TestHost.BuildReadyAsync();
        RuntimeConfig config = provider.GetRequiredService<RuntimeConfig>();
        config.Config.Page.DeepSeekFetchFallback = true;
        config.Config.Llm.ApiKey = "sk-test-key";
        using PageService pages = Service(provider, _ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") }, out List<string> hosts);

        PageResult result = await pages.ReadAsync("https://www.zhihu.com/question/1");

        Assert.Equal("blocked", result.Status);
        Assert.Empty(hosts); // 完全没发请求（含官方抓取）
    }

    [Fact]
    public async Task 未配置Key时跳过官方抓取()
    {
        using ServiceProvider provider = await TestHost.BuildReadyAsync();
        RuntimeConfig config = provider.GetRequiredService<RuntimeConfig>();
        config.Config.Page.DeepSeekFetchFallback = true;
        config.Config.Llm.ApiKey = "";
        using PageService pages = Service(provider, _ => Failed(), out List<string> hosts);

        PageResult result = await pages.ReadAsync(ArticleUrl);

        Assert.Equal("unavailable", result.Status);
        Assert.DoesNotContain(hosts, host => host.Contains("api.deepseek.com"));
    }
}
