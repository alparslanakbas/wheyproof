import { Deal } from './deal.model';
import { productHref, productMove, productPath, reviewPath, sizeFragment } from './product-link';

// Three sizes of one product, the page at the lowest row id (100).
function row(id: number, overrides: Partial<Deal> = {}): Deal {
  return {
    productId: id,
    productName: `Test Whey - ${id} lb`,
    pageProductId: 100,
    pageName: 'Test Whey',
    ...overrides,
  } as Deal;
}

const sizes = [row(100), row(101), row(102)];
const single = { productId: 7, productName: 'Test Creatine 300 g', pageProductId: 7, pageName: null, sizes: null } as Deal;

describe('product addresses', () => {
  it('all sizes of a product share one page, and the size stays out of the path', () => {
    expect(productPath(row(102))).toBe('/product/100/test-whey');
    expect(reviewPath(row(102))).toBe('/review/100/test-whey');
    expect(productHref(row(102))).toBe('/product/100/test-whey#size-102');
  });

  it('a product sold in one size has no size in its address', () => {
    expect(sizeFragment(single)).toBeUndefined();
    expect(productHref(single)).toBe('/product/7/test-creatine-300-g');
  });

  it('a row from a backend that does not know pages yet is its own page', () => {
    expect(productHref({ productId: 9, productName: 'Old Backend 5 lb' })).toBe('/product/9/old-backend-5-lb');
  });
});

describe('productMove', () => {
  it('the right address stays', () => {
    expect(productMove(row(100, { sizes }), 100, 'test-whey')).toBeNull();
    expect(productMove(single, 7, 'test-creatine-300-g')).toBeNull();
  });

  it('the old address of a size leads to the page and opens that size', () => {
    expect(productMove(row(102, { sizes }), 102, 'test-whey-102-lb')).toEqual({ id: 100, slug: 'test-whey', fragment: 'size-102' });
  });

  it('a size the store no longer sells leads to the page without naming it', () => {
    expect(productMove(row(103, { sizes }), 103, 'test-whey-103-lb')).toEqual({ id: 100, slug: 'test-whey' });
  });

  it('an email link has no name, and opens the size it is about even when that is the page id', () => {
    expect(productMove(row(100, { sizes }), 100, null)).toEqual({ id: 100, slug: 'test-whey', fragment: 'size-100' });
    expect(productMove(single, 7, null)).toEqual({ id: 7, slug: 'test-creatine-300-g' });
  });

  it("an outdated name on the page's own address names no size: the browser may hold one the server can't see", () => {
    expect(productMove(row(100, { sizes }), 100, 'test-whey-100-lb')).toEqual({ id: 100, slug: 'test-whey' });
  });

  it('a page no longer sold leads to the page that replaced it', () => {
    expect(productMove(row(100, { sizes: [], replacementProductId: 500 }), 100, 'test-whey')).toEqual({ id: 500, slug: 'test-whey' });
  });

  it('a name without letters or digits never redirects to itself', () => {
    const nameless = { productId: 8, productName: '™', pageProductId: 8, pageName: null, sizes: null } as Deal;
    expect(productMove(nameless, 8, null)).toBeNull();
  });
});
