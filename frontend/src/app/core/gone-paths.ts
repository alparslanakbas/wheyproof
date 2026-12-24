// The comparison pages closed on 24 Dec 2026: brand pairs without enough
// products (brand-comparison-index.ts) and every pair of products
// (comparison.service.ts).
const GONE_PREFIXES = ['/compare/', '/compare-products/'];

/**
 * Whether "not found" is final at this address, so the server answers 410
 * instead of 404. Nothing but comparisons ever lived under these two paths, so
 * a page missing there is a closed pair or one that never existed. For pages
 * removed for good Google's crawl budget guide asks for 404 or 410 and advises
 * against noindex, which still costs a read every time.
 *
 * @param path the request's path, base path included ("/uk/compare/a-vs-b").
 */
export function isGonePath(path: string, basePath: string): boolean {
  return GONE_PREFIXES.some((prefix) => path.startsWith(`${basePath}${prefix}`));
}
