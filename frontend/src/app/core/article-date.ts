import { MARKET } from './market';

// An article's date in the market's zone ("January 1, 2027"). Not Angular's date
// pipe: it ignores a zone name such as America/New_York without an error and shows
// the server's or the visitor's own day.
export function formatArticleDate(value: string): string {
  return new Intl.DateTimeFormat(MARKET.locale, {
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    timeZone: MARKET.timeZone,
  }).format(new Date(value));
}
