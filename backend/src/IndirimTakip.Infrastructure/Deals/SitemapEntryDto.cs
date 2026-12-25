namespace IndirimTakip.Infrastructure.Deals;

// One entry per product PAGE, not per size (see ProductPageRefresher).
//
// HasReviewContent: a product review page enters the sitemap only when it has
// at least one real content source (the brand's description or a nutrition
// table); otherwise thin pages would be offered to Google for crawling. The page
// itself stays available for every product (if linked); it just isn't in the
// sitemap.
//
// PriceMoved: a size of the product has had more than one price. Only those
// product pages are indexed and in the sitemap (4 Dec 2026, see
// DealDto.PriceMoved).
public record SitemapEntryDto(int Id, string Name, DateTimeOffset LastModifiedAt, bool HasReviewContent, bool PriceMoved);
