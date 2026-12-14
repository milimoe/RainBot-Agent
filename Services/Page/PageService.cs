using Microsoft.Extensions.Caching.Memory;
using RainBot.Services.Config;

namespace RainBot.Services.Page;

/// <summary>供工具和后续自动预取共用的入口；缓存有界，失败仅影响当前 URL。</summary>
public sealed class PageService(PageReaderHttp http, SiteReaderRegistry readers, RuntimeConfig config,
    ILogger<PageService> logger, DeepSeekPageFetcher? fetcher = null) : IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 512 });
    private readonly SemaphoreSlim _concurrency = new(4, 4);

    public async Task<PageResult> ReadAsync(string input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Uri url;
        try { url = PageUrlPolicy.Validate(input); }
        catch (InvalidOperationException ex) { return new("blocked", "", Error: ex.Message); }
        if (BilibiliReader.TryGetBvid(url) is { } bvid) url = BilibiliReader.VideoUrl(bvid);
        if (GitHubLink.Parse(url.AbsoluteUri) is { } github) url = github.Url;
        string identity = BilibiliReader.IsBilibiliHost(url.Host) || BilibiliReader.IsShortLink(url) ? http.BilibiliCacheIdentity : "";
        string cacheKey = identity + url.AbsoluteUri;
        if (_cache.TryGetValue(cacheKey, out PageResult? cached)) return cached!;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.Config.Page.RequestTimeoutSeconds, 1, 60)));
        bool entered = false;
        PageResult result;
        try
        {
            await _concurrency.WaitAsync(timeout.Token);
            entered = true;
            result = await readers.ReadAsync(url, http,
                Math.Clamp(config.Config.Page.MaxResponseKb, 1, 2048) * 1024, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { result = new("timeout", url.AbsoluteUri, Error: "读取超时，未取得页面内容。"); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or System.Text.Json.JsonException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            // 不记录地址参数、响应正文或可能含地址的异常详情。
            logger.LogDebug("页面读取失败：{Host} / {ErrorType}", url.IdnHost, ex.GetType().Name);
            result = new("unavailable", url.AbsoluteUri, Error: ex is InvalidOperationException ? ex.Message : "无法读取页面，不能据此推断内容。");
        }
        finally { if (entered) _concurrency.Release(); }
        // 直连失败（需要登录 / 靠脚本渲染 / 反爬拦截）时，可选地改由 DeepSeek 官方抓取补正文；
        // 风控与策略拦截（blocked / risk）不改用官方抓取，避免绕过既定站点策略。
        if (result.Status is "unavailable" or "timeout" && fetcher?.Enabled == true)
        {
            // 兜底单独计时：不与已超时的直连读取共用额度，但总时长仍受 RequestTimeoutSeconds 约束。
            using CancellationTokenSource fetchBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            fetchBudget.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.Config.Page.RequestTimeoutSeconds, 1, 60)));
            try
            {
                PageResult? fetched = await fetcher.FetchAsync(url, fetchBudget.Token);
                if (fetched != null) result = fetched;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 官方抓取超出自身预算：保留直连的失败结果，不把兜底超时升级成整轮异常。
            }
        }
        _cache.Set(cacheKey, result, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = result.Status == "ok"
                ? TimeSpan.FromMinutes(Math.Clamp(config.Config.Page.CacheMinutes, 1, 1440)) : TimeSpan.FromSeconds(60)
        });
        if (result.Status == "ok" && result.Url != url.AbsoluteUri)
            _cache.Set(identity + result.Url, result, new MemoryCacheEntryOptions { Size = 1,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(Math.Clamp(config.Config.Page.CacheMinutes, 1, 1440)) });
        return result;
    }

    public void Dispose() { _cache.Dispose(); _concurrency.Dispose(); }
}
