/**
 * Which pages with health information ask to be in a search index.
 *
 * The guides, the calculators, the "Which supplement?" pages and the glossary
 * were drafted with AI and none of them links to a source. Health is a field
 * where wrong information can harm the reader, so search engines hold such
 * pages to the strictest standard, and they weigh on the whole site
 * (25 Dec 2026, after Google dropped nearly all of ours in October).
 *
 * They stay open to visitors. A page comes back into the index once it has
 * been rewritten with its sources and checked: add its path here.
 */
const INDEXED_HEALTH_PAGES: ReadonlySet<string> = new Set([
  // Not health advice: a report on prices, from our own measurements.
  '/guides/are-supplement-sales-real',
]);

export function isHealthPageIndexed(path: string): boolean {
  return INDEXED_HEALTH_PAGES.has(path);
}
