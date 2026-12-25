import { brandSlug } from './brand-slug';

/**
 * Which brand comparisons (/compare/a-vs-b) are pages of the site.
 *
 * A comparison averages each brand's prices per category, so it needs enough
 * products behind both brands: a small brand's "average" often rests on a
 * single product, a number that looks like a statistic but isn't. Two brands
 * that both reach the threshold have a page. Every other pair is closed: no
 * link, no sitemap entry, and its address answers 410 (gone-paths.ts).
 *
 * The closed pairs used to be left out of the sitemap, then to say noindex
 * (19 Nov 2026). Neither was enough while every brand page linked to all of
 * them, about 200 links a page: Googlebot had found ~3,400 pairs, and from 4 to
 * 24 Dec half of its reads (1,296 of 2,521) still went to brand and product
 * comparisons. A page for every combination is also the pattern of Google's
 * scaled content policy.
 *
 * The page, the brand pages' links and the sitemap (server.ts) all ask here, so
 * they can't drift apart. To reopen pairs, lower this number.
 */
export const MIN_PRODUCTS_FOR_COMPARISON = 40;

/** Slugs of the brands that can be compared. Counts come from the brand x
 *  category pairs (/api/brand-category-pairs), summed per brand.
 *
 *  Every size counts, because the averages are over prices and every size has
 *  its own. productCount used to mean the same; since 25 Dec 2026 it counts a
 *  product once, like the lists. */
export function comparableBrandSlugs(
  pairs: readonly { brandName: string; productCount: number; sizeCount?: number }[],
): Set<string> {
  const pricesByBrand = new Map<string, number>();
  for (const pair of pairs) {
    const slug = brandSlug(pair.brandName);
    pricesByBrand.set(slug, (pricesByBrand.get(slug) ?? 0) + (pair.sizeCount ?? pair.productCount));
  }
  return new Set(
    [...pricesByBrand].filter(([, count]) => count >= MIN_PRODUCTS_FOR_COMPARISON).map(([slug]) => slug),
  );
}

/** Whether two different brands, given as slugs, have a comparison page. */
export function hasComparisonPage(slugA: string, slugB: string, comparable: ReadonlySet<string>): boolean {
  return slugA !== slugB && comparable.has(slugA) && comparable.has(slugB);
}

/**
 * A pair's one address: the slugs in alphabetical order (a-vs-b, never b-vs-a),
 * otherwise the same comparison would live at two addresses.
 */
export function comparisonSlug(slugA: string, slugB: string): string {
  return [slugA, slugB].sort().join('-vs-');
}
