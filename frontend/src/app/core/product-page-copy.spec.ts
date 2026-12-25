import { withoutListPage } from './product-page-copy';

describe('withoutListPage', () => {
  it('drops the list page from a product or review address', () => {
    expect(withoutListPage('/product/29/gold-standard-whey?page=26', '')).toBe('/product/29/gold-standard-whey');
    expect(withoutListPage('/product/29?page=2', '')).toBe('/product/29');
    expect(withoutListPage('/review/29/gold-standard-whey?page=2', '')).toBe('/review/29/gold-standard-whey');
  });

  it('works under the base path of the UK section', () => {
    expect(withoutListPage('/uk/product/29/whey?page=26', '/uk')).toBe('/uk/product/29/whey');
  });

  it('keeps the other parameters and the size the address opens with', () => {
    expect(withoutListPage('/product/29/whey?utm_source=x&page=3#size-31', '')).toBe('/product/29/whey?utm_source=x#size-31');
  });

  it('leaves an address without a list page and every real list alone', () => {
    for (const address of ['/product/29/whey', '/product/29/whey?utm_source=x', '/?page=3', '/brand/kaged?page=2', '/category/creatine?page=2', '/compare-products?page=2']) {
      expect(withoutListPage(address, '')).toBeNull();
    }
    expect(withoutListPage('/product/29/whey?page=2', '/uk')).toBeNull();
  });
});
