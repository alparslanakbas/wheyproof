import { movedBrandPath } from './moved-brand';

describe('movedBrandPath', () => {
  it('leads to the same page of the brand that took the products over', () => {
    expect(movedBrandPath('/brand/allmax-nutrition', '')).toBe('/brand/allmax');
    expect(movedBrandPath('/brand/allmax-nutrition/', '')).toBe('/brand/allmax');
    expect(movedBrandPath('/brand/allmax-nutrition/amino-acids', '')).toBe('/brand/allmax/amino-acids');
    expect(movedBrandPath('/uk/brand/allmax-nutrition', '/uk')).toBe('/uk/brand/allmax');
  });

  it('leaves every other address alone', () => {
    for (const path of ['/brand/allmax', '/brand/kaged', '/compare/allmax-nutrition-vs-ghost', '/brand/allmax-nutrition/a/b', '/']) {
      expect(movedBrandPath(path, '')).toBeNull();
    }
    expect(movedBrandPath('/brand/allmax-nutrition', '/uk')).toBeNull();
  });
});
