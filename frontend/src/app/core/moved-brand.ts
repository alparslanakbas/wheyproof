// Brands that were merged with another record of the same brand, old slug first.
//
// Until 25 Dec 2026 one retailer's "ALLMAX Nutrition" had a page of its own next to "AllMax". People and crawlers opened
// it a few times a day, and after the merge it answered 404.
const MOVED_BRANDS: ReadonlyMap<string, string> = new Map([['allmax-nutrition', 'allmax']]);

const BRAND_PAGE = /^\/brand\/([^/]+)(\/[^/]+)?\/?$/;

/**
 * The same page under the brand's present name; null for every other address.
 *
 * @param path base path included ("/uk/brand/allmax-nutrition").
 */
export function movedBrandPath(path: string, basePath: string): string | null {
  if (!path.startsWith(`${basePath}/`)) return null;
  const page = BRAND_PAGE.exec(path.slice(basePath.length));
  const slug = page ? MOVED_BRANDS.get(page[1]) : undefined;
  return slug ? `${basePath}/brand/${slug}${page?.[2] ?? ''}` : null;
}
