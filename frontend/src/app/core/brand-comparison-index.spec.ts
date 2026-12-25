import { describe, expect, it } from 'vitest';
import {
  MIN_PRODUCTS_FOR_COMPARISON,
  comparableBrandSlugs,
  comparisonSlug,
  hasComparisonPage,
} from './brand-comparison-index';

describe('comparableBrandSlugs', () => {
  it('sums a brand over its categories', () => {
    const slugs = comparableBrandSlugs([
      { brandName: 'Optimum Nutrition', productCount: 25 },
      { brandName: 'Optimum Nutrition', productCount: 15 },
    ]);
    expect([...slugs]).toEqual(['optimum-nutrition']);
  });

  it('needs the threshold, not one product less', () => {
    const slugs = comparableBrandSlugs([
      { brandName: 'Ghost', productCount: MIN_PRODUCTS_FOR_COMPARISON },
      { brandName: 'Kaged', productCount: MIN_PRODUCTS_FOR_COMPARISON - 1 },
    ]);
    expect(slugs.has('ghost')).toBe(true);
    expect(slugs.has('kaged')).toBe(false);
  });

  // The averages are over prices, and every size has one. Counting products would have closed the pages of six brands.
  it('counts sizes, not products', () => {
    const slugs = comparableBrandSlugs([
      { brandName: 'Ghost', productCount: 12, sizeCount: MIN_PRODUCTS_FOR_COMPARISON },
      { brandName: 'Kaged', productCount: 12, sizeCount: MIN_PRODUCTS_FOR_COMPARISON - 1 },
    ]);
    expect([...slugs]).toEqual(['ghost']);
  });

  it('answers in slugs, the form the comparison address uses', () => {
    const slugs = comparableBrandSlugs([{ brandName: 'Transparent Labs', productCount: 50 }]);
    expect(slugs.has('transparent-labs')).toBe(true);
    expect(slugs.has('Transparent Labs')).toBe(false);
  });
});

describe('hasComparisonPage', () => {
  const comparable = new Set(['ghost', 'nutricost']);

  it('needs both brands over the threshold', () => {
    expect(hasComparisonPage('ghost', 'nutricost', comparable)).toBe(true);
    expect(hasComparisonPage('ghost', 'kaged', comparable)).toBe(false);
    expect(hasComparisonPage('kaged', 'panda', comparable)).toBe(false);
  });

  it('needs two different brands', () => {
    expect(hasComparisonPage('ghost', 'ghost', comparable)).toBe(false);
  });
});

describe('comparisonSlug', () => {
  it('gives a pair one address, whichever brand comes first', () => {
    expect(comparisonSlug('nutricost', 'ghost')).toBe('ghost-vs-nutricost');
    expect(comparisonSlug('ghost', 'nutricost')).toBe('ghost-vs-nutricost');
  });
});
