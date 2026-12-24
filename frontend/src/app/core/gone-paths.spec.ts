import { isGonePath } from './gone-paths';

describe('isGonePath', () => {
  it('covers both kinds of comparison page', () => {
    expect(isGonePath('/compare/chike-vs-kaged', '')).toBe(true);
    expect(isGonePath('/compare-products/29-vs-603', '')).toBe(true);
  });

  it('covers the UK section under its base path', () => {
    expect(isGonePath('/uk/compare/grenade-vs-usn', '/uk')).toBe(true);
    expect(isGonePath('/uk/compare-products/29-vs-603', '/uk')).toBe(true);
  });

  it('leaves the comparison tool and every other page alone', () => {
    for (const path of ['/compare-products', '/', '/product/29/x', '/brand/kaged', '/compare']) {
      expect(isGonePath(path, '')).toBe(false);
    }
  });
});
