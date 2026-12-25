import { Deal } from './deal.model';
import { productPageJsonLd, productPageMeta, productPageTrail } from './product-page-meta';

function row(id: number, label: string, overrides: Partial<Deal> = {}): Deal {
  return {
    productId: id,
    productName: `Test Whey - ${label}`,
    pageProductId: 100,
    pageName: 'Test Whey',
    size: label,
    category: 'protein-powder',
    brandName: 'TestBrand',
    imageUrl: null,
    inStock: true,
    currentPrice: 20,
    discountPercent: 0,
    description: null,
    canonicalProductId: null,
    servingSizeGrams: null,
    servingsPerPackage: null,
    proteinPerServingGrams: null,
    priceMoved: true,
    isStale: false,
    ...overrides,
  } as Deal;
}

const sizes = [row(101, '1 lb', { currentPrice: 19.99 }), row(100, '2 lb', { currentPrice: 34.5, discountPercent: 12 }), row(102, '5 lb', { currentPrice: 70, inStock: false })];
const page = { ...sizes[1], sizes };
const single = row(7, '1 lb', { productName: 'Test Creatine 300 g', pageProductId: 7, pageName: null, sizes: null });
const ORIGIN = 'https://example.com';

describe('productPageMeta', () => {
  it('several sizes: one title without a size, and what all of them cost', () => {
    const meta = productPageMeta(page);
    expect(meta.title).toBe('Test Whey Price & Price History | TestBrand');
    expect(meta.canonicalPath).toBe('/product/100/test-whey');
    expect(meta.ogTitle).toContain('$19.99 to $70.00');
    expect(meta.description).toMatch(/^Test Whey comes in 3 sizes, \$19\.99 to \$70\.00 today\. 1 of them is really below the usual price\./);
  });

  it('the same for every size of the page, so a crawler never sees two versions', () => {
    const other = { ...sizes[2], sizes };
    expect(productPageMeta(other).title).toBe(productPageMeta(page).title);
    expect(productPageMeta(other).canonicalPath).toBe(productPageMeta(page).canonicalPath);
    expect(productPageMeta(other).description).toBe(productPageMeta(page).description);
  });

  it('one size: as before', () => {
    const meta = productPageMeta(single);
    expect(meta.canonicalPath).toBe('/product/7/test-creatine-300-g');
    expect(meta.description).toContain('Test Creatine 300 g costs $20.00 today.');
  });

  it('a long name loses the closing line, not the prices', () => {
    const name = 'Test Hydrolyzed Whey Protein Isolate Powder With Digestive Enzymes and Probiotics';
    const long = sizes.map((s) => ({ ...s, pageName: name, productName: s.productName.replace('Test Whey', name) }));
    const { description } = productPageMeta({ ...long[1], sizes: long });
    expect(description).toMatch(/usual price\.$/);
    expect(description.length).toBeLessThanOrEqual(180);
  });

  it('a duplicate points at the main page', () => {
    expect(productPageMeta({ ...page, canonicalProductId: 40 }).canonicalPath).toBe('/product/40/test-whey');
  });

  it('in the index only while on sale and once a price has moved', () => {
    expect(productPageMeta(page).noIndex).toBe(false);
    expect(productPageMeta({ ...page, priceMoved: false }).noIndex).toBe(true);
    // One size gone is not the product gone.
    expect(productPageMeta({ ...page, isStale: true }).noIndex).toBe(false);
    expect(productPageMeta({ ...page, sizes: [], isStale: true }).noIndex).toBe(true);
    expect(productPageMeta({ ...single, isStale: true }).noIndex).toBe(true);
  });
});

describe('productPageJsonLd', () => {
  it('several sizes: a ProductGroup with a Product and an Offer per size', () => {
    const data = productPageJsonLd(page, ORIGIN) as any;
    expect(data['@type']).toBe('ProductGroup');
    expect(data.name).toBe('Test Whey');
    expect(data.productGroupID).toBe('100');
    expect(data.variesBy).toEqual(['https://schema.org/size']);
    expect(data.hasVariant.map((v: any) => [v.sku, v.size, v.offers.price, v.offers.url])).toEqual([
      ['101', '1 lb', '19.99', 'https://example.com/product/100/test-whey#size-101'],
      ['100', '2 lb', '34.50', 'https://example.com/product/100/test-whey#size-100'],
      ['102', '5 lb', '70.00', 'https://example.com/product/100/test-whey#size-102'],
    ]);
    expect(data.hasVariant[2].offers.availability).toBe('https://schema.org/OutOfStock');
  });

  it('flavors are not marked as sizes', () => {
    const flavors = ['Lemon', 'Berry'].map((flavor, i) => row(100 + i, flavor, { size: '30 servings' }));
    expect(productPageJsonLd({ ...flavors[0], sizes: flavors }, ORIGIN)).not.toHaveProperty('variesBy');
  });

  it('one size, or one left on sale: a plain Product with that price', () => {
    expect(productPageJsonLd(single, ORIGIN)).toMatchObject({ '@type': 'Product', name: 'Test Creatine 300 g', sku: '7' });
    const left = productPageJsonLd({ ...sizes[2], isStale: true, sizes: [sizes[0]] }, ORIGIN) as any;
    expect([left['@type'], left.name, left.sku, left.offers.price]).toEqual(['Product', 'Test Whey', '101', '19.99']);
  });

  it('stock the store does not report is left out', () => {
    const data = productPageJsonLd({ ...single, inStock: null }, ORIGIN) as any;
    expect(data.offers).not.toHaveProperty('availability');
  });

  it('the breadcrumb carries the same name and address', () => {
    expect(productPageTrail(page).map((item) => item.path)).toEqual(['/', '/category/protein-powder', '/product/100/test-whey']);
    expect(productPageTrail(page).at(-1)?.name).toBe('Test Whey');
  });
});
