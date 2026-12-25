using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IndirimTakip.Infrastructure.Deals;

/// <summary>
/// Recomputes the price summary fields on <c>Products</c>.
///
/// <b>WHY IT EXISTS (measured on the Turkish site).</b> 97.7% of a
/// <c>/api/deals</c> request was spent inside PostgreSQL: COUNT 654 ms + data
/// query 1,437 ms, 49 ms in C#. The cause: the query ran 6-8 correlated subqueries
/// over <c>PriceHistories</c> for EVERY one of 2,713 products (last price, 30-day
/// high/low, and the same subqueries again for the discount percentage). The
/// (<c>ProductId, ScrapedAt</c>) index already existed; the problem wasn't the
/// cost of one lookup but repeating it 2,713 times.
///
/// Here the same information is computed with ONE set-based query and written to
/// the product.
///
/// <b>DERIVED DATA.</b> These fields aren't a source; <c>PriceHistories</c> stays
/// the single source of truth. If the columns were dropped they could be
/// recomputed; if wrong, they can be corrected.
///
/// <b>THE WINDOW IS FIXED AT 30 DAYS.</b> If <c>GetDealsAsync</c> gets a
/// <c>days</c> other than 30, the query falls back to the old live calculation;
/// that path stays on purpose.
///
/// <b>REFERENCE PRICE = USUAL PRICE (2026-10-03; narrowed on 2026-12-24, below).</b> The highest price seen on
/// at least <see cref="UsualPriceDays"/> DIFFERENT days in the window; if the
/// current price is above it (a price rise) or there is none (a new product),
/// the current price, so the discount is 0. It used to be the plain high, and a
/// price seen in a single scrape made a 30-day "verified discount": measured
/// on the UK site, 157 of 162 discounts rested on a price seen for less than a
/// week (the Turkish site's homepage led with a "70.1%" discount that was a
/// price rise after a few days' spike). The threshold is the owner's decision
/// ("a week's price"). The column keeps its name and changes meaning on
/// purpose: list queries drop products with a NULL reference, so a new column
/// would have dropped products with short histories. The lists' discount
/// filter, percentage and sorting already read this column; the product page,
/// favorites, the preferred band and the homepage/brand stats computed the
/// reference live (the window's high) and all read this column now too,
/// falling back to the live calculation while it's still empty (a new product).
///
/// <b>RAISING A PRICE AND TAKING IT BACK IS NOT A DISCOUNT (2026-12-24, completed on 2026-12-25).</b> The rule
/// above took the HIGHEST price of a week, so a store that raised a price and waited had the raised price counted
/// as usual, and coming back to the old one (or a little above it) showed as a "real drop": Bodybuilding.com's
/// Signature CLA was $11.99 for 33 days, $19.99 for 19 days and $11.99 again, labelled "40%". Today's price now has
/// to be below what the product sold for BEFORE it began. No discount when, before today's price began, the product
///  - sold for today's price or less on at least <see cref="UsualPriceDays"/> of the 30 days. Not "at one same
///    price": Myprotein changes prices every few days, so none of its low prices ever filled seven days;
///  - sold for today's price or less on at least a third of the <see cref="LongWindowDays"/> days. A month-long rise
///    doesn't fit in 30 days; a rise becomes the usual price only once it has lasted two months.
/// "Before" means before the sale began: a small step up inside a sale (<see cref="SameSaleShare"/>) starts no new
/// price, or a sale's own days would erase its label (a SNICKERS bundle at £58.99, 50.99 for a week, then 51.99).
/// The usual price is the lower of the two bounds: $38 raised to $50 and now $36 says 5%, not 28%. The October rule
/// stays as the upper bound, so the change only narrows. Measured on the price history: 60 of 68 US labels and 60
/// of 338 UK labels are left on 2026-12-24 (a Myprotein sale after 21 days at a raised price), 155 of 189 and 373 of
/// 399 on Black Friday. Same rule as the Turkish site's, where the threshold was chosen.
///
/// <b>A FEW CENTS ARE NOT A DISCOUNT (2026-12-25).</b> BulkSupplements went from $21.97 to $21.96 and had the "real
/// drop" label; 4 of 60 US labels and 2 of 60 UK ones were such roundings. The price has to be at most
/// <see cref="DropShare"/> of the usual one.
///
/// <b>FRESHNESS.</b> The reference price comes from a SLIDING 30-day window,
/// so it changes even without a new scrape once an old point leaves the window.
/// That's why it is recomputed after every scrape. The drift is at most one
/// scrape round and can only come from a point 30 days old dropping out.
/// </summary>
public sealed class PriceSummaryRefresher(AppDbContext db, ILogger<PriceSummaryRefresher> logger)
{
    /// <summary>
    /// The window the summary covers. <c>GetDealsAsync</c> can use the precomputed
    /// fields only for a <c>days</c> equal to this value.
    /// </summary>
    public const int WindowDays = 30;

    /// <summary>
    /// The least number of different days (UTC) a price must be seen to count as
    /// usual, both in the window and in the 30 days before a drop. The owner's
    /// decision: a week.
    /// </summary>
    public const int UsualPriceDays = 7;

    /// <summary>
    /// The long span before a drop: a product sold for today's price or less on at least
    /// <c>1 / LongWindowShare</c> of these days (and at least a week) is not discounted.
    /// </summary>
    public const int LongWindowDays = 90;

    /// <inheritdoc cref="LongWindowDays"/>
    public const int LongWindowShare = 3;

    /// <summary>
    /// Days cheaper than today's price, but at least this share of it, belong to the same sale. Anything cheaper (part
    /// of the way back from a half-price sale) is a price of its own, and those days count against today's.
    /// </summary>
    public const decimal SameSaleShare = 0.9m;

    /// <summary>
    /// Today's price counts as a drop when it is at most this share of the usual one: anything under 1% is a store
    /// rounding its prices.
    /// </summary>
    public const decimal DropShare = 0.99m;

    /// <summary>
    /// A longer break in a product's price history makes it count as restarted: the usual price and the
    /// 30-day low come only from the points AFTER the break.
    /// </summary>
    /// <remarks>
    /// Why (2026-10-06): an ON bundle unseen since 2026-09-30 came back through the home tunnel with
    /// different contents, and with September's $237.56 still the usual price, $47.68 showed as an "80% real
    /// drop". We can't know a product left and came back, nor that its new price compares with the old
    /// one, so a returning product shows no drop until it earns a usual price again (7 days).
    /// The threshold was measured (live, last 30 days): on ProteinAvcisi 419 products have a longest break
    /// over 48 hours, mostly one missed run at once-a-day sources, and 53 over 72 hours; US 17 and UK 9 over
    /// 72 hours. The ON case was 5 days.
    /// </remarks>
    public const int GapHours = 72;

    public async Task<int> RefreshAsync(CancellationToken cancellationToken = default)
    {
        // One statement, set-based. NO per-product loop; that would be the very
        // problem we are fixing.
        //
        // `latest`       : the newest price point (one row per product via DISTINCT ON)
        // `segment`      : the first scrape after the last break longer than GapHours (NULL if none)
        // `price_window` : highest/lowest price of the last 30 days (after the break, if any)
        // `daily`        : on how many different days each price was seen in that span
        // `usual`        : the highest price seen on at least UsualPriceDays days (the upper bound)
        // `dropped`      : for products under that price, the last moment before today's sale began: the last scrape at a
        //                  price above today's (or below SameSaleShare of it). Only the label's candidates are computed.
        // `earlier_days` : the lowest price of each of the LongWindowDays days up to that moment
        // `earlier`      : the lower of two bounds, the UsualPriceDays-th cheapest of the last WindowDays days and the
        //                  last day of the cheapest third of all; each is the edge of "sold for this price or less on
        //                  that many days". Points before a break count too, because they can only remove a label: a
        //                  product that vanished for a few days and came back dearer must not lose its old low price
        //                  (2026-12-25, 45 labels on the UK site). The upper bound (`usual`) still starts after it.
        // `whole`        : lowest price and first scrape of the whole history ("lowest since" badge, see TrackedLow).
        //                  Reads the whole table: 0.9 s on the US database, 0.2 s on the UK one (2026-10-20).
        //
        // A product with an empty window (not scraped for 30 days) keeps a NULL
        // reference as before, and products with NO price history keep NULL
        // fields; queries already leave those products out (stale/no data).
        const string sql = """
            WITH latest AS (
                SELECT DISTINCT ON (ph."ProductId")
                       ph."ProductId", ph."Price", ph."StoreOldPrice", ph."ScrapedAt"
                FROM "PriceHistories" ph
                ORDER BY ph."ProductId", ph."ScrapedAt" DESC
            ),
            segment AS (
                SELECT a."ProductId",
                       MAX(a."ScrapedAt") FILTER (WHERE a."ScrapedAt" - a.previous > @gapThreshold) AS start
                FROM (
                    SELECT ph."ProductId", ph."ScrapedAt",
                           LAG(ph."ScrapedAt") OVER (PARTITION BY ph."ProductId" ORDER BY ph."ScrapedAt") AS previous
                    FROM "PriceHistories" ph
                    WHERE ph."ScrapedAt" >= @windowStart
                ) a
                GROUP BY a."ProductId"
            ),
            price_window AS (
                SELECT ph."ProductId",
                       MAX(ph."Price") AS highest,
                       MIN(ph."Price") AS lowest
                FROM "PriceHistories" ph
                JOIN segment s ON s."ProductId" = ph."ProductId"
                WHERE ph."ScrapedAt" >= COALESCE(s.start, @windowStart)
                GROUP BY ph."ProductId"
            ),
            daily AS (
                SELECT ph."ProductId", ph."Price",
                       COUNT(DISTINCT (ph."ScrapedAt" AT TIME ZONE 'UTC')::date) AS days
                FROM "PriceHistories" ph
                JOIN segment s ON s."ProductId" = ph."ProductId"
                WHERE ph."ScrapedAt" >= COALESCE(s.start, @windowStart)
                GROUP BY ph."ProductId", ph."Price"
            ),
            usual AS (
                SELECT d."ProductId", MAX(d."Price") AS price
                FROM daily d
                WHERE d.days >= @usualDays
                GROUP BY d."ProductId"
            ),
            dropped AS (
                SELECT latest."ProductId", MAX(ph."ScrapedAt") AS last_other
                FROM latest
                JOIN usual ON usual."ProductId" = latest."ProductId" AND usual.price > latest."Price"
                JOIN "PriceHistories" ph ON ph."ProductId" = latest."ProductId"
                 AND (ph."Price" > latest."Price" OR ph."Price" < latest."Price" * @sameSale)
                WHERE ph."ScrapedAt" >= @windowStart
                GROUP BY latest."ProductId"
            ),
            earlier_days AS (
                SELECT ph."ProductId", MIN(ph."Price") AS price,
                       BOOL_OR(ph."ScrapedAt" >= d.last_other - @window) AS recent
                FROM dropped d
                JOIN "PriceHistories" ph ON ph."ProductId" = d."ProductId"
                WHERE ph."ScrapedAt" <= d.last_other
                  AND ph."ScrapedAt" >= d.last_other - @longWindow
                GROUP BY ph."ProductId", (ph."ScrapedAt" AT TIME ZONE 'UTC')::date
            ),
            earlier AS (
                -- With fewer days than the subscript the element is NULL, and LEAST skips it.
                SELECT e."ProductId",
                       LEAST((ARRAY_AGG(e.price ORDER BY e.price) FILTER (WHERE e.recent))[@usualDays],
                             (ARRAY_AGG(e.price ORDER BY e.price))
                                 [GREATEST(@usualDays, CEIL(COUNT(*)::numeric / @longShare)::int)]) AS price
                FROM earlier_days e
                GROUP BY e."ProductId"
            ),
            whole AS (
                SELECT ph."ProductId", MIN(ph."Price") AS lowest, MIN(ph."ScrapedAt") AS first
                FROM "PriceHistories" ph
                GROUP BY ph."ProductId"
            ),
            fresh AS (
                SELECT latest."ProductId", latest."Price", latest."StoreOldPrice", latest."ScrapedAt",
                       price_window.lowest,
                       -- LEAST skips NULL (not a candidate: no `earlier`). No usual price, one below today's or a
                       -- drop under 1%: the current price, so no discount.
                       CASE WHEN price_window."ProductId" IS NULL THEN NULL
                            WHEN latest."Price" <= LEAST(usual.price, earlier.price) * @dropShare
                                THEN LEAST(usual.price, earlier.price)
                            ELSE latest."Price" END AS reference,
                       -- After a break in the window the product restarted: tracking starts at the first scrape
                       -- after the break and its lowest is the window's (after the break).
                       COALESCE(segment.start, whole.first) AS tracked_since,
                       CASE WHEN segment.start IS NULL THEN whole.lowest ELSE price_window.lowest END AS tracked_lowest
                FROM latest
                LEFT JOIN price_window ON price_window."ProductId" = latest."ProductId"
                LEFT JOIN usual ON usual."ProductId" = latest."ProductId"
                LEFT JOIN earlier ON earlier."ProductId" = latest."ProductId"
                LEFT JOIN segment ON segment."ProductId" = latest."ProductId"
                LEFT JOIN whole ON whole."ProductId" = latest."ProductId"
            )
            UPDATE "Products" p
            SET "LatestPrice"           = fresh."Price",
                "LatestStoreOldPrice"   = fresh."StoreOldPrice",
                "LatestScrapedAt"       = fresh."ScrapedAt",
                "ReferencePrice30"      = fresh.reference,
                "LowestPrice30"         = fresh.lowest,
                "TrackedSince"          = fresh.tracked_since,
                "LowestTrackedPrice"    = fresh.tracked_lowest,
                "PriceSummaryUpdatedAt" = @now
            FROM fresh
            WHERE p."Id" = fresh."ProductId"
              AND (
                    p."LatestPrice"      IS DISTINCT FROM fresh."Price"
                 OR p."LatestStoreOldPrice" IS DISTINCT FROM fresh."StoreOldPrice"
                 OR p."LatestScrapedAt" IS DISTINCT FROM fresh."ScrapedAt"
                 OR p."ReferencePrice30" IS DISTINCT FROM fresh.reference
                 OR p."LowestPrice30"   IS DISTINCT FROM fresh.lowest
                 OR p."TrackedSince"    IS DISTINCT FROM fresh.tracked_since
                 OR p."LowestTrackedPrice" IS DISTINCT FROM fresh.tracked_lowest
              );
            """;

        var now = DateTimeOffset.UtcNow;
        var windowStart = now.AddDays(-WindowDays);

        var affected = await db.Database.ExecuteSqlRawAsync(
            sql,
            [
                new Npgsql.NpgsqlParameter("windowStart", windowStart),
                new Npgsql.NpgsqlParameter("window", TimeSpan.FromDays(WindowDays)),
                new Npgsql.NpgsqlParameter("usualDays", UsualPriceDays),
                new Npgsql.NpgsqlParameter("longWindow", TimeSpan.FromDays(LongWindowDays)),
                new Npgsql.NpgsqlParameter("longShare", LongWindowShare),
                new Npgsql.NpgsqlParameter("sameSale", SameSaleShare),
                new Npgsql.NpgsqlParameter("dropShare", DropShare),
                new Npgsql.NpgsqlParameter("gapThreshold", TimeSpan.FromHours(GapHours)),
                new Npgsql.NpgsqlParameter("now", now),
            ],
            cancellationToken);

        logger.LogInformation("Price summary updated: {Count} products changed.", affected);
        return affected;
    }
}
