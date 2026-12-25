using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using IndirimTakip.Core.Scraping;
using Microsoft.Extensions.Logging;

namespace IndirimTakip.Infrastructure.Scraping.Shopify;

/// <summary>
/// Collects a Shopify store's catalog from its public products.json endpoint.
/// </summary>
/// <remarks>
/// <b>One class, many stores.</b> The Turkish site had a scraper class per
/// brand, and most of them differed only in name and URL. On the US shortlist
/// almost every brand is on Shopify, so the difference is data
/// (<see cref="ShopifyStores"/>), not code.
///
/// <b>Prices must be in the store's market currency</b> (USD for the US site,
/// GBP for the UK section). Shopify localises by visitor country, and our
/// server is in Frankfurt: on 2026-09-11, 17 of 18 stores answered in USD but
/// Optimum Nutrition answered in EUR, which would have shown euro amounts
/// under a dollar sign without any error. Every request asks for the market
/// currency, and each crawl first checks the storefront's own currency marker;
/// a store that still answers in another currency is skipped rather than ingested.
///
/// <b>Each size is its own product.</b> A Shopify product holds every size and
/// flavor as variants with their own prices (Nutricost whey: 1.5 lb, 2 lb and
/// 5 lb on one page). Taking one variant would publish an arbitrary size's
/// price. Variants are grouped by their non-flavor options; flavors of one
/// size collapse into a single product priced at the cheapest in-stock one,
/// because an out-of-stock flavor cannot be bought.
///
/// <b>A 429 is retried once, then stops the crawl but keeps what was
/// collected.</b> Dropping a partial catalog would lose that day's price
/// points for everything fetched. The single retry is for stores that throttle
/// intermittently: Kaged (behind Cloudflare) answered 429 on its FIRST page in
/// two of three cycles on 2026-09-19, one of them six hours after the previous
/// cycle, and 200 to a single request right after; giving up at once left it
/// with no prices for the cycle. Only once, so a store that keeps refusing us
/// isn't pressed harder.
///
/// <b>An empty page ends the crawl, not a short one.</b> Shopify pages the
/// whole catalog first and drops the products the requested market doesn't
/// sell after, so a page can hold far fewer than 250 products with more on the
/// next. Optimum Nutrition /en-gb answered 49, then 23, then none; stopping at
/// the short first page had kept those 23 off the site since the store was
/// added (measured 2026-10-05). The price is one more request per store.
/// </remarks>
/// <param name="rateLimitRetryDelay">Wait before the one retry; tests pass zero.</param>
/// <param name="pageDelay">Gap between catalog pages; tests pass zero.</param>
public sealed partial class ShopifyStoreScraper(
    HttpClient httpClient, ShopifyStore store, ILogger<ShopifyStoreScraper> logger,
    TimeSpan? rateLimitRetryDelay = null, TimeSpan? pageDelay = null)
    : IBrandScraper, IProductDetailFetcher
{
    // Only stores that print the nutrition panel as text on the product page
    // (see ShopifyStore.NutritionOnPage); the backfill skips every other store.
    public bool HasProductDetails => store.NutritionOnPage;

    /// <summary>
    /// Reads the Nutrition Facts panel from the product page's text. Published
    /// only when it passes the same calorie check as label images; the fields
    /// are the ones that check covers. No description: US pages don't show one.
    /// </summary>
    public async Task<ProductDetails> FetchDetailsAsync(string productUrl, CancellationToken cancellationToken = default)
    {
        var none = new ProductDetails(null, null, null);
        if (!store.NutritionOnPage)
            return none;

        var html = await httpClient.GetStringAsync(productUrl, cancellationToken);
        // A UK page prints per 100 g and per serving; a US one the Nutrition Facts panel, read from
        // structured JSON first (Naked), then the visible panel text (Quest).
        var reading = store.StoreMarket == SiteMarket.Uk
            ? NutritionLabels.UkNutritionTable.Read(html)
            : NutritionLabels.PageNutritionJson.Read(html, HandleFrom(productUrl)) ?? NutritionLabels.PageNutritionText.Read(html);
        if (reading is null)
            return none;

        var nutritionJson = NutritionParser.BuildNutritionJson(reading.Rows.Select(r => (r.Label, r.Amount)));
        return new ProductDetails(null, nutritionJson, reading.ProteinGrams, reading.ServingSizeGrams);
    }

    public const string HttpClientName = "shopify";

    // The market's currency AND country: the country decides which prices
    // (with or without VAT) and which products a store shows (see SiteMarket.Country).
    private string MarketQuery => $"currency={store.StoreMarket.Currency}&country={store.StoreMarket.Country}";
    private const int PageSize = 250;

    private readonly TimeSpan retryDelay = rateLimitRetryDelay ?? TimeSpan.FromMinutes(1);
    private const int MaxPages = 20;

    // Polite gap between catalog pages. One store (Ghost) answered 429 to a
    // handful of quick requests during the survey.
    private readonly TimeSpan pageGap = pageDelay ?? TimeSpan.FromSeconds(1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    // Shopify product types that are never supplements (case-insensitive).
    // "ATHLETICS" is Ghost's clothing line; "pantry" is Nutricost's spice range.
    private static readonly HashSet<string> ExcludedProductTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "gift card", "gift cards", "apparel", "clothing", "merch", "merchandise", "accessories",
        "accessory", "gear", "shaker", "shakers", "hats", "headwear", "athletics", "pantry", "drinkware",
        // Added with the 2026-09-14 stores: AnimalPak files 30 tees, bags and
        // shakers as "Apparel and Accessories", Bounce its shirts as "T-Shirt",
        // MusclePharm a storefront placeholder as "Hidden". Ultimate Paleo
        // lists reseller price sheets as "Wholesale": real rows, but not a
        // price a shopper can pay.
        "apparel and accessories", "t-shirt", "t-shirts", "hidden", "wholesale",
        // Added with the 2026-10-08 stores: True Nutrition sells the add-ins for its
        // custom blends as "Boost" (100 mg of cordyceps for $1) and "Flavor", not
        // sold on their own; 1st Phorm lists app plans and coaching certifications.
        "boost", "flavor", "app", "certification",
    };

    private static readonly HashSet<string> ColorOptionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "color", "colour", "colors", "colours",
    };

    // An option that describes flavor rather than a different package. Matched
    // as a word, not as the whole name: stores qualify it ("Protein Flavor",
    // "Thavage Pre-Workout (Flavor)", "Whey Isolate Flavor - 30 servings/bag").
    // An exact-name list missed those, so every flavor combination of a stack
    // counted as a size and became its own product: 72 rows for one Raw
    // Nutrition stack, 50 for a Promix bundle (measured 2026-09-13).
    internal static bool IsFlavorOption(string optionName) => FlavorOptionRegex().IsMatch(optionName);

    // An option that picks how often the product ships, not which package it is.
    // DMoose files it as "Subscription type" with "One-time" and "Sub"; counted
    // as a size it doubled every row (measured 2026-09-18: one pre-workout
    // became four rows). The recurring variants are dropped rather than grouped:
    // a subscribe-and-save price is not a price a shopper can pay once, and
    // showing it would undercut the comparison with a price nobody can check out.
    internal static bool IsSubscriptionOption(string optionName) =>
        SubscriptionOptionRegex().IsMatch(optionName);

    /// <summary>True for the variant value that ships once ("One-time", "Single purchase").</summary>
    internal static bool IsOneTimeValue(string? optionValue) =>
        string.IsNullOrWhiteSpace(optionValue) || OneTimeValueRegex().IsMatch(optionValue);

    public string BrandName => store.BrandName;
    public string BaseUrl => store.BaseUrl;

    public async Task<IReadOnlyList<ScrapedProduct>> ScrapeAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMarketCurrencyAsync(cancellationToken);

        var result = new List<ScrapedProduct>();
        var seller = store.IsRetailer ? SellerFromBaseUrl(store.BaseUrl) : null;

        for (var page = 1; page <= MaxPages; page++)
        {
            ShopifyProductsResponse? response;
            try
            {
                response = await GetPageAsync(page, cancellationToken);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                logger.LogWarning("{Store}: rate limited on page {Page} after a retry; keeping {Count} products.",
                    store.BrandName, page, result.Count);
                break;
            }

            if (response is null || response.Products.Count == 0)
                break;

            foreach (var product in response.Products)
                result.AddRange(ToScrapedProducts(product, store, seller));

            // No "short page = last page" shortcut: the market filter runs after
            // paging (see the remarks), so only an empty page ends the crawl.
            await Task.Delay(pageGap, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// One catalog page; a 429 is retried once, after the time its <c>Retry-After</c> asks for
    /// (<see cref="retryDelay"/> without one). Longer than <see cref="RetryAfter.MaxWait"/>: no retry.
    /// </summary>
    private async Task<ShopifyProductsResponse?> GetPageAsync(int page, CancellationToken cancellationToken)
    {
        var url = $"{store.BaseUrl}/products.json?limit={PageSize}&page={page}&{MarketQuery}";
        using (var first = await httpClient.GetAsync(url, cancellationToken))
        {
            if (first.StatusCode != HttpStatusCode.TooManyRequests)
                return await ReadPageAsync(first, cancellationToken);

            var wait = RetryAfter.Of(first, retryDelay, DateTimeOffset.UtcNow);
            var source = first.Headers.RetryAfter is null ? "no Retry-After" : "Retry-After";
            if (wait > RetryAfter.MaxWait)
            {
                logger.LogInformation("{Store}: rate limited on page {Page}; Retry-After asks for {Delay}, so not before the next cycle.",
                    store.BrandName, page, wait);
                throw new HttpRequestException("Rate limited beyond the longest wait.", null, HttpStatusCode.TooManyRequests);
            }

            logger.LogInformation("{Store}: rate limited on page {Page}; retrying once in {Delay} ({Source}).",
                store.BrandName, page, wait, source);
            await Task.Delay(wait, cancellationToken);
        }

        using var retry = await httpClient.GetAsync(url, cancellationToken);
        return await ReadPageAsync(retry, cancellationToken);
    }

    private static async Task<ShopifyProductsResponse?> ReadPageAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ShopifyProductsResponse>(JsonOptions, cancellationToken);
    }

    private async Task EnsureMarketCurrencyAsync(CancellationToken cancellationToken)
    {
        var required = store.StoreMarket.Currency;

        string html;
        try
        {
            html = await httpClient.GetStringAsync($"{store.BaseUrl}?{MarketQuery}", cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "{Store}: storefront did not load; relying on the currency parameter.", store.BrandName);
            return;
        }

        var currency = ParseStorefrontCurrency(html);
        if (currency is null)
        {
            logger.LogWarning("{Store}: storefront does not declare a currency; relying on the currency parameter.", store.BrandName);
            return;
        }

        if (!currency.Equals(required, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{store.BrandName}: storefront currency is {currency}, not {required}. Skipped so that prices in the wrong currency never reach the site.");
        }
    }

    /// <summary>The storefront's active currency from Shopify's page marker, or null.</summary>
    internal static string? ParseStorefrontCurrency(string html)
    {
        var match = StorefrontCurrencyRegex().Match(html);
        return match.Success ? match.Groups["code"].Value.ToUpperInvariant() : null;
    }

    // Nothing under a dollar on these stores is a supplement: Quest lists
    // loyalty rewards (a scarf, a watch) at $0.01 and Ascent sells "Shipping
    // Protection" at $0.75 (measured 2026-09-11). The floor also keeps a zero
    // price out of the discount maths.
    private const decimal MinimumPrice = 1m;

    // From 10 kg up a package is a wholesale drum: BulkSupplements sells up to
    // 30 kg, one of them at $68,474. The largest consumer tub in the survey was
    // a 20 lb gainer (9.07 kg), so the line sits just above it.
    private const decimal WholesaleGrams = 10_000m;

    internal static IEnumerable<ScrapedProduct> ToScrapedProducts(ShopifyProduct product, ShopifyStore store, string? seller)
    {
        if (store.OnlyHandles is { } handles && !handles.Contains(product.Handle))
            yield break;
        if (store.SkipHandles is { } skip && skip.Contains(product.Handle))
            yield break;

        if (IsExcluded(product, store))
            yield break;

        var title = product.Title.Trim();
        var brand = store.IsRetailer ? product.Vendor?.Trim() : null;

        // The store's product type ("PRE-WORKOUT", "Carb Powders") is a useful
        // second signal next to the name.
        var categoryText = string.IsNullOrWhiteSpace(product.ProductType) ? title : $"{title} {product.ProductType}";
        var category = InferCategory(product, categoryText, brand ?? store.BrandName);

        if (store.OnlyCategories is { } allowed && (category is null || !allowed.Contains(category)))
            yield break;

        var subscriptionPositions = product.Options
            .Where(o => IsSubscriptionOption(o.Name))
            .Select(o => o.Position)
            .ToList();

        var sizePositions = product.Options
            .Where(o => !IsFlavorOption(o.Name) && !IsSubscriptionOption(o.Name))
            .Select(o => o.Position)
            .OrderBy(p => p)
            .ToList();

        var priced = product.Variants.Where(v => v.Price >= MinimumPrice).ToList();
        // Recurring plans are dropped, but only when the product is also sold
        // once: a store that offers nothing else would otherwise lose the row
        // entirely, and an unbuyable row is worse than a subscription price.
        var oneTime = priced.Where(v => subscriptionPositions.All(p => IsOneTimeValue(OptionValue(v, p)))).ToList();
        if (oneTime.Count > 0)
            priced = oneTime;

        var groups = priced
            .GroupBy(v => SizeKey(v, sizePositions))
            .ToList();

        var hasSizeDimension = groups.Any(g => g.Key.Length > 0);
        var names = RowNames(title, groups.Select(g => SizeValues(g.First(), sizePositions)).ToList());

        // Product-level: every size row shares the product's images.
        var labelImage = NutritionLabels.NutritionLabelImagePicker.Pick(product.Images.Select(i => i.Src));

        foreach (var (group, name) in groups.Zip(names))
        {
            var inStock = group.Where(v => v.Available).ToList();
            if (store.OnlyInStock && inStock.Count == 0)
                continue;

            var chosen = (inStock.Count > 0 ? inStock : group.ToList()).MinBy(v => v.Price)!;
            var label = group.Key;

            if (ProductAttributeParser.PieceGrams(ProductAttributeParser.ExtractSize(name)) >= WholesaleGrams)
                continue;

            // Supplement Hunt sells short-dated stock as a size of its own, "60ct (Best
            // Before Sept 1, 2026)", one of them past its date (2026-10-08). That is a
            // clearance lot, not the product's price, and it would top every cheapest list.
            if (ShortDatedRegex().IsMatch(name))
                continue;

            // A size-specific link lands the shopper on that size. Products with
            // no size dimension keep the plain URL.
            //
            // THE URL IS THE ROW'S IDENTITY across crawls (ingestion matches on
            // it), so the variant in it must not move. The cheapest in-stock
            // variant does move: a flavor sells out or goes on sale, the link
            // changes, and the next crawl opens a new product while the old row
            // goes stale with the price history. The group's lowest variant id
            // is stable and still lands on the same size; the price keeps coming
            // from the cheapest in-stock flavor.
            var url = hasSizeDimension
                ? $"{store.BaseUrl}/products/{product.Handle}?variant={group.Min(v => v.Id)}"
                : $"{store.BaseUrl}/products/{product.Handle}";

            yield return new ScrapedProduct(
                Name: name,
                Url: url,
                ImageUrl: product.Images.Count > 0 ? product.Images[0].Src : null,
                Category: category,
                Price: chosen.Price,
                StoreOldPrice: chosen.CompareAtPrice > chosen.Price ? chosen.CompareAtPrice : null,
                BrandName: brand,
                InStock: inStock.Count > 0,
                Seller: seller,
                ServingsPerPackage: ProductAttributeParser.ExtractServings(label.Length > 0 ? label : title),
                NutritionLabelImageUrl: labelImage);
        }
    }

    private static bool IsExcluded(ShopifyProduct product, ShopifyStore store)
    {
        var type = product.ProductType?.Trim();
        if (!string.IsNullOrEmpty(type) && ExcludedProductTypes.Contains(type))
            return true;

        // Ghost keeps a hidden parent record per product line ("GHOST® WHEY")
        // next to the real listings, one per flavor. The parent has no image,
        // no product type and duplicates the flavored listings (67 of 492
        // products, all image-less, measured 2026-09-12).
        if (product.Tags.Any(t => t.Equals("base_product", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (IsOtherMarketOnly(product.Tags, store.StoreMarket))
            return true;

        // Structural apparel/merch signals, independent of the title's wording.
        // Measured across all 18 stores on 2026-09-12: a "Color" option matched
        // 174 products and letter sizes (S/M/L/XL) matched apparel and knee
        // sleeves only; neither matched a single supplement. Supplements vary
        // by flavor and weight or count, never by color or letter size.
        if (product.Options.Any(o => ColorOptionNames.Contains(o.Name.Trim())))
            return true;

        if (product.Variants.Any(v => IsLetterSize(v.Option1) || IsLetterSize(v.Option2) || IsLetterSize(v.Option3)))
            return true;

        // Retailers file their own gear under a vendor such as
        // "Bodybuilding.com Accessories" (weightlifting belts).
        if (store.IsRetailer && product.Vendor is { } vendor
            && (vendor.Contains("accessor", StringComparison.OrdinalIgnoreCase)
                || vendor.Contains("apparel", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Checkout add-ons sold as products: SavedBy "Package Protection" (24
        // price tiers each on Gorilla Mind and Raw Nutrition, up to $40.97) and
        // the Bodybuilding.com membership (measured 2026-09-13), and RYSE's
        // "Build Your Bundle!", a $3.33 placeholder for its bundle builder
        // (2026-10-08). SavedBy renamed its add-on "100% Satisfaction Guarantee"
        // and 27 price tiers of it came in at Gorilla Mind (2026-12-25). The $1
        // floor doesn't catch them. Sample packs are real, buyable products and
        // stay.
        if (NonProductServiceRegex().IsMatch(product.Title))
            return true;

        return ApparelOrMerchRegex().IsMatch(product.Title)
            || NonSupplementProductFilter.IsAccessoryOrApparel(product.Title);
    }

    /// <summary>
    /// Category from the title and product type; two fallbacks ONLY when that
    /// finds nothing, so a product that already has a category never changes.
    /// </summary>
    /// <remarks>
    /// 1. Brand stripped (the normal rule): a retailer's "Proteinocean Creatine"
    ///    must not become protein because of the brand name.
    /// 2. Brand kept: when the brand's own name is the product word, stripping
    ///    leaves nothing. "Ultimate Paleo Protein, Vanilla" became ", Vanilla"
    ///    and 18 of that store's 40 rows had no category (measured 2026-09-14).
    /// 3. Tags that SAY they are a category: AnimalPak names products "Animal
    ///    Fury" or "Animal Cuts" and states the kind only as "Category:Pre
    ///    Workout" or "Category: Fat Burners".
    ///
    /// <b>Free tags were tried and dropped.</b> Using every tag categorised 242
    /// rows across the existing stores in a before/after crawl, and many were
    /// wrong: Naked Fiber, Naked Reds and a mushroom blend as protein powder,
    /// Ghost digestive enzymes as pre-workout, a face cream as vitamins, a
    /// coffee as hydration. It also let 262 herbal extracts through
    /// BulkSupplements' sport-only filter. Stores tag for marketing, not
    /// taxonomy, so an unlabelled tag says nothing about the product.
    /// </remarks>
    private static string? InferCategory(ShopifyProduct product, string categoryText, string brandName)
    {
        var category = ProductAttributeParser.InferCategory(categoryText, brandName)
            ?? ProductAttributeParser.InferCategory(categoryText);

        if (category is not null)
            return category;

        var declared = product.Tags
            .Select(t => CategoryTagRegex().Match(t))
            .Where(m => m.Success)
            .Select(m => m.Groups["kind"].Value);

        return ProductAttributeParser.InferCategory(string.Join(" ", declared), brandName);
    }

    /// <summary>
    /// A product tagged for other Shopify markets and not for this instance's one.
    /// </summary>
    /// <remarks>
    /// Naked Nutrition lists EU/UK editions (450 g, 2280 g, 600 g...) in the
    /// same products.json as its US catalog, tagged <c>market-eu</c> and
    /// <c>market-uk</c>. Their pages don't exist on the US storefront: measured
    /// 2026-09-16, the product page and its .json both 404 with the storefront
    /// already reporting country US and USD, while a US product answered 200.
    /// We were publishing those rows, so "Go to store" landed shoppers on a 404.
    /// A product that also carries <c>market-us</c> stays: the rule only drops
    /// what is explicitly for somewhere else. The UK section reads the same
    /// tags the other way round: its own are market-uk (Naked's spelling) and
    /// market-gb (the ISO code a store could use as well).
    ///
    /// Not every dead Naked row carries the tag: four "- 480g"/"- 240g"
    /// pre-workouts don't, and nothing in their product data tells them apart
    /// from the US listings. Those are caught when their page 404s twice (see
    /// ProductDetailBackfillService.RecordPageNotFound).
    /// </remarks>
    internal static bool IsOtherMarketOnly(IEnumerable<string> tags, SiteMarket? market = null)
    {
        string[] own = (market ?? SiteMarket.Us) == SiteMarket.Uk ? ["market-uk", "market-gb"] : ["market-us"];
        var markets = tags
            .Select(t => t.Trim())
            .Where(t => t.StartsWith("market-", StringComparison.OrdinalIgnoreCase))
            .ToList();

        return markets.Count > 0
            && !markets.Any(t => own.Contains(t, StringComparer.OrdinalIgnoreCase));
    }

    // "Category:Pre Workout", "Category: Fat Burners".
    [GeneratedRegex(@"^\s*category\s*:\s*(?<kind>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex CategoryTagRegex();

    // ".../products/double-chocolate-whey-protein-2lb?variant=123" -> the handle.
    internal static string HandleFrom(string productUrl)
    {
        var path = new Uri(productUrl).AbsolutePath;
        var marker = path.IndexOf("/products/", StringComparison.OrdinalIgnoreCase);
        return marker < 0 ? string.Empty : path[(marker + "/products/".Length)..].Trim('/');
    }

    private static bool IsLetterSize(string? value) =>
        value is not null && LetterSizeRegex().IsMatch(value.Trim());

    private static string? OptionValue(ShopifyVariant variant, int position) =>
        position switch { 1 => variant.Option1, 2 => variant.Option2, 3 => variant.Option3, _ => null };

    private static string SizeKey(ShopifyVariant variant, List<int> positions) =>
        string.Join(" / ", SizeValues(variant, positions));

    private static List<string> SizeValues(ShopifyVariant variant, List<int> positions) =>
        // Runs of spaces collapse to one: Optimum Nutrition UK writes one size as
        // "2.73  kg (8 servings)", "2.73 kg  (8 servings)" and "2.73 kg (8 servings)",
        // and compared as written that one size became three rows at the same price
        // (six sizes, 13 rows, measured 2026-10-05). The merged group keeps the
        // lowest variant id, so the row that already existed keeps its identity and
        // the extra rows go stale on their own.
        positions
            .Select(p => OptionValue(variant, p))
            .Where(v => !string.IsNullOrWhiteSpace(v) && !v.Equals("Default Title", StringComparison.OrdinalIgnoreCase))
            .Select(v => SpaceRunRegex().Replace(PerUnitPriceNoteRegex().Replace(v!, ""), " ").Trim())
            .ToList();

    /// <summary>
    /// The name of each size row, "{title} - {label}", leaving out the option values the name already says.
    /// </summary>
    /// <remarks>
    /// BulkSupplements repeats its form option in most titles: "Creatine Monohydrate (Micronized) Powder"
    /// sold as "Powder / 500 Grams (1.1 lbs)", or "GABA Capsules" as "Capsule / 240 Veg Capsules". A page
    /// title has room for about 60 characters, so the repeated word pushed out the size, the only part
    /// that tells the rows apart: on 2026-10-06, 108 of the 258 US product pages whose title another
    /// product also had were BulkSupplements sizes. Estimated on the stored names, leaving the repeats out
    /// changes about 600 of its 799 rows and leaves 31 of the 108 (forms the title does not say:
    /// "NAG Capsules - Powder / 500 Grams").
    ///
    /// A value is left out when the title says it, when another value of the label says it ("Capsule" in
    /// "240 Veg Capsules"; a trailing plural s counts) or when it repeats an earlier value ("Pink Lemonade /
    /// Pink Lemonade"). If that would give two rows of the product the same name, the product keeps its
    /// full labels. The URL, not the name, is the row's identity, so a shorter name updates the same row.
    ///
    /// A title can say every value at once: "Creatine Monohydrate Powder - 300g, 500g &amp; 1kg" named its three sizes
    /// all alike, at three prices (2026-12-25). Then the label is written even though the title has it.
    /// </remarks>
    internal static List<string> RowNames(string title, IReadOnlyList<IReadOnlyList<string>> labels)
    {
        var trimmed = labels.Select(values => RowName(title, WithoutRepeats(title, values))).ToList();
        if (AllDifferent(trimmed))
            return trimmed;

        var full = labels.Select(values => RowName(title, values)).ToList();
        return AllDifferent(full)
            ? full
            : labels.Select(values => values.Count == 0 ? title : $"{title} - {string.Join(" / ", values)}").ToList();
    }

    private static bool AllDifferent(List<string> names) =>
        names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Count;

    private static string RowName(string title, IReadOnlyList<string> values)
    {
        var label = string.Join(" / ", values);
        return label.Length == 0 || title.Contains(label, StringComparison.OrdinalIgnoreCase)
            ? title
            : $"{title} - {label}";
    }

    private static List<string> WithoutRepeats(string title, IReadOnlyList<string> values)
    {
        var kept = new List<string>();
        for (var i = 0; i < values.Count; i++)
        {
            var value = values[i];
            var saidElsewhere = Says(title, value)
                || values.Where((other, j) => j != i && !other.Equals(value, StringComparison.OrdinalIgnoreCase))
                    .Any(other => Says(other, value))
                || kept.Contains(value, StringComparer.OrdinalIgnoreCase);
            if (!saidElsewhere)
                kept.Add(value);
        }
        return kept;
    }

    // Whole words only: "Gel" is not said by "Softgels", "Capsule" is said by "Capsules".
    private static bool Says(string text, string value) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(value)}s?(?![\p{{L}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRunRegex();

    // A price note a store writes into an option label: Auri's "3-Pack ($34.99
    // ea)" is its subscription price per bag, while the one-time 3-pack costs
    // $165 (measured 2026-09-19). In a product name next to our own price it
    // reads as a contradiction, and the price shown is already ours.
    [GeneratedRegex(@"\s*\(\s*\$?\s*[0-9][0-9.,]*\s*(ea|each)\.?\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex PerUnitPriceNoteRegex();

    private static string SellerFromBaseUrl(string baseUrl)
    {
        var host = new Uri(baseUrl).Host;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    [GeneratedRegex(@"\b(package|shipping|order|delivery|route)\s+(protection|insurance)\b|\bmembership\b|\bwarranty\b|\bsatisfaction\s+guarantee\b|\bbuild\s+(your|a)\s+(own\s+)?bundle\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonProductServiceRegex();

    [GeneratedRegex(@"\bbest\s+before\b|\bexpir(es|y|ation)\b|\bshort[\s-]?dated\b", RegexOptions.IgnoreCase)]
    private static partial Regex ShortDatedRegex();

    [GeneratedRegex(@"\b(flavors?|flavours?|tastes?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FlavorOptionRegex();

    [GeneratedRegex(@"\b(subscription|subscribe|autoship|auto-?ship|delivery|purchase type|frequency)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex SubscriptionOptionRegex();

    // "One-time", "One time purchase", "Single", and the British "One-Off
    // Purchase" (LOUCO). Anything else under a subscription option is a
    // recurring plan.
    [GeneratedRegex(@"\b(one\s*-?\s*(time|off)|single|once)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OneTimeValueRegex();

    [GeneratedRegex(@"Shopify\.currency\s*=\s*\{\s*""active""\s*:\s*""(?<code>[A-Za-z]{3})""")]
    private static partial Regex StorefrontCurrencyRegex();

    // A whole option value that is a clothing size. Anchored, so "Large Tub"
    // or "5 lb" never match.
    [GeneratedRegex(@"^(xxs|xs|s|m|l|xl|xxl|xxxl|[2-5]xl|small|medium|large|x-large|xx-large|xxx-large)$", RegexOptions.IgnoreCase)]
    private static partial Regex LetterSizeRegex();

    // English apparel and merch words, as whole words. Some words need their
    // qualifier because they also appear in supplement titles:
    // - "caps" alone means capsules ("Ashwagandha 120 Caps"), so only dad,
    //   swim and baseball caps match;
    // - "bottle" is a count ("Magnesium Glycinate 1 Bottle"), so only drink
    //   bottles match;
    // - "cup" is food ("PB Cup Nut Butter") and "cooler" can be a flavor name;
    // - "tumbler" is left out: Transparent Labs bundles a real tub with one.
    //
    // 2026-12-25: 31 more leaks, found by reading the names without a category:
    // recipe books and an e-book (one was listed as a protein powder), face creams,
    // a milk frother, an ice roller and Nutricost's pet line, chews for dogs among
    // the joint support for people. "Pets" only in the plural: PET is a plastic.
    // Checked against every name in both databases, nothing else matches.
    [GeneratedRegex(@"\b((t-?)?shirts?|button\s*downs?|tees?|tank\s*tops?|tanks?|hoodies?|crewnecks?|sweatshirts?|sweatpants|joggers?|shorts|socks|hats?|beanies?|snapbacks?|(baseball|dad|swim)\s*caps?|headbands?|jackets?|leggings|sports?\s*bras?|apparel|towels?|backpacks?|duff(el|le)s?|gym\s*bags?|mystery\s*(bottles?|box(es)?|bags?)|cooler\s*bags?|retro\s*cooler|totes?|stickers?|posters?|keychains?|lockbox(es)?|scarf|scarves|watch(es)?|(exercise|resistance)\s*bands?|(weight)?lifting\s*belts?|gift\s*cards?|shipping\s*protection|free\s*shipping|shakers?|(blender|water|sport|squeeze|trimr|classic|green)\s*bottles?|jugs?|mugs?|(metal|enamel)\s*cups?|crunchcup|pill\s*(cases?|organizers?)|funnels?|lanyards?|empty\s*capsules|pantry|drinkware|e-?books?|recipe\s*books?|cook\s*books?|meal\s*plans?|face\s*(creams?|serums?)|frothers?|hair\s*wraps?|ice\s*rollers?|hot/cold\s*pads?|premium\s*caps?|mystery\s*items?|pets)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex ApparelOrMerchRegex();
}
