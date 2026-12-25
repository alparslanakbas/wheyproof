// The section, an id, and the name when the address carries one.
const PRODUCT_PAGE = /^\/(product|review)\/\d+(\/[^/]+)?\/?$/;

/**
 * A product or review address without its "page" parameter; null when it has
 * none or is another kind of page.
 *
 * Until 19 Sep 2026 every card of a list copied the list's page number into
 * its product link. Google has asked for 3,764 of those copies and still comes
 * back to them: 167 reads from 14 to 24 Dec, about one in six of the pages it
 * read here. The canonical tag keeps them out of the index, but only a
 * permanent redirect ends the reading.
 *
 * In the app the parameter remembers the list page behind an open product;
 * after a reload that list starts at its first page. Other parameters stay.
 *
 * @param address path and query, base path included ("/uk/product/1/whey?page=2").
 */
export function withoutListPage(address: string, basePath: string): string | null {
  const url = new URL(address, 'https://x');
  if (!url.searchParams.has('page') || !url.pathname.startsWith(`${basePath}/`)) return null;
  if (!PRODUCT_PAGE.test(url.pathname.slice(basePath.length))) return null;
  url.searchParams.delete('page');
  return url.pathname + url.search + url.hash;
}
