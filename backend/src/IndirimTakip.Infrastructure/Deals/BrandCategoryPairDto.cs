namespace IndirimTakip.Infrastructure.Deals;

// For brand x category pages: how many products each brand has in each
// category. Only pairs that HAVE products are returned; opening pages for empty
// combinations would produce thin content.
//
// ProductCount is what the page lists: a product once, however many sizes it has. SizeCount counts every size, which is
// what the averages of the brand comparisons rest on (see brand-comparison-index.ts in the front end).
public record BrandCategoryPairDto(string BrandName, string Category, int ProductCount, int SizeCount);
