using System.Text;
using IndirimTakip.Core.Caching;
using IndirimTakip.Infrastructure.Deals;

namespace IndirimTakip.Api.Endpoints;

// Monthly price index (/price-index). The table is refreshed at the end of every scrape cycle
// (ScrapingBackgroundService), which then clears the public data cache these endpoints sit in.
internal static class PriceIndexEndpoints
{
    public static void MapPriceIndexEndpoints(this WebApplication app, string cachePolicy, string? adminApiKey)
    {
        app.MapGet("/api/price-index", async (PriceIndexService index, CancellationToken ct) =>
            Results.Ok(await index.ReadAsync(ct)))
            .CacheOutput(cachePolicy);

        // The download behind the page's Dataset markup, for reporters and researchers (CC BY 4.0).
        app.MapGet("/api/price-index.csv", async (PriceIndexService index, CancellationToken ct) =>
            Results.File(
                Encoding.UTF8.GetBytes(PriceIndexService.Csv(await index.ReadAsync(ct))),
                "text/csv; charset=utf-8",
                "wheyproof-price-index.csv"))
            .CacheOutput(cachePolicy);

        // By hand: right after a deploy or a change of method, without waiting for the next cycle.
        app.MapPost("/api/dev/price-index/refresh", async (
            PriceIndexService index, IPublicCacheRefresher cache, CancellationToken ct) =>
        {
            var rows = await index.RefreshAsync(DateTimeOffset.UtcNow, ct);
            await cache.RefreshAsync(ct);
            return Results.Ok(new { rows });
        }).RequireAdminKey(adminApiKey);
    }
}
