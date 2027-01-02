import { formatArticleDate } from './article-date';

describe('formatArticleDate', () => {
  // 01:01 UTC is still the evening before in New York. Angular's date pipe said January 2 here, whatever zone name it
  // was given (2027-01-02).
  it("uses the market's day, not the server's", () => {
    expect(formatArticleDate('2027-01-02T01:01:36Z')).toBe('January 1, 2027');
  });
});
