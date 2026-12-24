import { ComparisonService } from './comparison.service';

describe('ComparisonService', () => {
  it('links every pair to the one tool page, the ids after the "#"', () => {
    // A crawler drops the "#" part, so there is no page per pair to find.
    expect(ComparisonService.link(603, 29)).toEqual({ commands: ['/compare-products'], fragment: '29-vs-603' });
  });

  it('reads back the pair it writes', () => {
    expect(ComparisonService.parsePair(ComparisonService.link(603, 29).fragment ?? null)).toEqual([29, 603]);
  });

  it('refuses anything that is not two different products', () => {
    for (const pair of [null, '', '29', '29-vs-', '29-vs-29', '0-vs-5', '-1-vs-5', '1.5-vs-2', '1-vs-2-vs-3', 'a-vs-b']) {
      expect(ComparisonService.parsePair(pair)).toBeNull();
    }
  });
});
