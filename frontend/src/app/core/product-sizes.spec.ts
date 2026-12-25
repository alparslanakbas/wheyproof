import { Deal } from './deal.model';
import { formatPrice } from './market';
import { PRODUCT_CARD, measureText, sizeIdFromFragment, sizeLabel, sizeMeasure, sizeToShow, sizeWord } from './product-sizes';

function size(id: number, label: string, overrides: Partial<Deal> = {}): Deal {
  return {
    productId: id,
    productName: `Test Whey - ${label}`,
    pageProductId: 100,
    pageName: 'Test Whey',
    size: label,
    currentPrice: 10,
    inStock: true,
    servingSizeGrams: null,
    servingsPerPackage: null,
    ...overrides,
  } as Deal;
}

function page(row: Deal, sizes: Deal[]): Deal {
  return { ...row, sizes };
}

describe('sizeIdFromFragment', () => {
  it('reads our own form only', () => {
    expect(sizeIdFromFragment('size-123')).toBe(123);
    for (const other of [null, '', 'coupons', 'size-', 'size-0', 'size-12a', '29-vs-603']) {
      expect(sizeIdFromFragment(other)).toBeNull();
    }
  });
});

describe('sizeToShow', () => {
  const small = size(101, '1 lb');
  const own = size(100, '2 lb');
  const big = size(102, '5 lb');

  it("the named size, otherwise the page's own row", () => {
    expect(sizeToShow(page(own, [small, own, big]), 102)).toBe(big);
    expect(sizeToShow(page(own, [small, own, big]), null)).toBe(own);
    expect(sizeToShow(page(own, [small, own, big]), 999)).toBe(own);
  });

  it('a sold-out row gives way to a size in stock, unless it is the one named', () => {
    const soldOut = size(100, '2 lb', { inStock: false });
    expect(sizeToShow(page(soldOut, [soldOut, big]), null)).toBe(big);
    expect(sizeToShow(page(soldOut, [soldOut, big]), 100)).toBe(soldOut);
    // Nothing in stock: the page's own row again.
    expect(sizeToShow(page(soldOut, [size(101, '1 lb', { inStock: false }), soldOut]), null)).toBe(soldOut);
  });

  it('unknown stock (null) is not "sold out"', () => {
    const unknown = size(100, '2 lb', { inStock: null });
    expect(sizeToShow(page(unknown, [small, unknown]), null)).toBe(unknown);
  });

  it('a row the store dropped gives way to a size on sale; with none left, or no sizes, the row itself', () => {
    expect(sizeToShow(page(own, [small, big]), null)).toBe(small);
    const gone = page(own, []);
    expect(sizeToShow(gone, 100)).toBe(gone);
    const single = { ...own, sizes: null };
    expect(sizeToShow(single, null)).toBe(single);
  });
});

describe('size names', () => {
  it("is the row's name without the product's", () => {
    expect(sizeLabel(size(1, '120 Cap / 25mg'))).toBe('120 Cap / 25mg');
    expect(sizeLabel(size(1, 'x', { productName: 'Test Whey', size: '2 lb' }))).toBe('2 lb');
    expect(sizeLabel(size(1, 'x', { productName: 'Test Whey', size: null }))).toBe('Test Whey');
  });

  it('flavors and bundles of one package size are options, not sizes', () => {
    expect(sizeWord([size(1, '1 lb'), size(2, '2 lb')])).toBe('size');
    expect(sizeWord([size(1, 'Lemon', { size: '30 servings' }), size(2, 'Berry', { size: '30 servings' })])).toBe('option');
    expect(sizeWord([size(1, '1 lb'), size(2, 'Trio', { size: null })])).toBe('option');
  });
});

describe('PRODUCT_CARD', () => {
  it('names the product, then the size its price belongs to', () => {
    const card = size(1, '5 lb', { productName: 'GOLD WHEY - 5 lb', pageName: 'GOLD WHEY' });
    expect(PRODUCT_CARD.title(card)).toBe('Gold Whey');
    expect(PRODUCT_CARD.size(card)).toBe('5 lb');
  });

  it('a product sold in one size keeps its name, package and flavor', () => {
    const single = size(1, '5 lb', { productName: 'Gold Whey', pageName: null, flavor: 'Vanilla' });
    expect(PRODUCT_CARD.title(single)).toBe('Gold Whey');
    expect(PRODUCT_CARD.size(single)).toBe('5 lb · Vanilla');
    expect(PRODUCT_CARD.size({ ...single, size: null, flavor: null })).toBeNull();
  });

  it('does not repeat the name when the size has none of its own', () => {
    expect(PRODUCT_CARD.size(size(1, '', { productName: 'Test Whey', size: null }))).toBeNull();
  });

  it('says how many options there are and what they cost', () => {
    const [low, high] = [formatPrice(13.97), formatPrice(25.97)];
    const card = size(1, '5 lb', { sizeCount: 7, lowestSizePrice: 13.97, highestSizePrice: 25.97 });
    expect(PRODUCT_CARD.options(card)).toBe(`7 options, ${low}–${high}`);
    // Flavors at one price.
    expect(PRODUCT_CARD.options({ ...card, highestSizePrice: 13.97 })).toBe('7 options');
    expect(PRODUCT_CARD.options({ ...card, sizeCount: null })).toBeNull();
    // An older backend during a deploy, or an endpoint that isn't a list.
    expect(PRODUCT_CARD.options(size(1, '5 lb'))).toBeNull();
  });
});

describe('sizeMeasure', () => {
  it('per serving when the sizes state their servings, the lowest one marked', () => {
    const list = [
      size(1, '30 Servings', { currentPrice: 15, servingsPerPackage: 30 }),
      size(2, '60 Servings', { currentPrice: 24, servingsPerPackage: 60 }),
    ];
    const measure = sizeMeasure(list);
    expect(list.map((s) => measureText(measure, s))).toEqual(['$0.50 per serving', '$0.40 per serving (lowest)']);
  });

  it('per pound when more sizes have a weight than servings; a size without one stays empty', () => {
    const list = [
      size(1, '1 lb', { currentPrice: 12, servingsPerPackage: 15 }),
      size(2, '5 lb', { currentPrice: 50 }),
      size(3, '120 capsules'),
    ];
    const measure = sizeMeasure(list);
    expect(list.map((s) => measureText(measure, s))).toEqual(['$12.00 per lb', '$10.00 per lb (lowest)', null]);
  });

  it('REGRESSION: "12 x 48g" is not a 48 g package, so it gets no price per weight or serving', () => {
    const box = size(3, '12 x 48g', { size: '48 g', servingSizeGrams: 48, currentPrice: 15 });
    const measure = sizeMeasure([size(1, '1 lb'), size(2, '2 lb'), box]);
    expect(measure?.prices.has(3)).toBe(false);
    // Its own servings count is the store's word for the whole box.
    const stated = size(4, '3 Packs - 66 servings', { size: '66 servings', servingsPerPackage: 66 });
    expect(sizeMeasure([stated, size(5, '22 servings', { servingsPerPackage: 22 })])?.prices.has(4)).toBe(true);
  });

  it('a box the backend read as a box counts with all its pieces', () => {
    const list = [
      size(1, '1 bar x 50 g', { size: '50 g', currentPrice: 2.5 }),
      size(2, '18 bars x 50 g', { size: '18 x 50 g', currentPrice: 40 }),
    ];
    const prices = sizeMeasure(list)?.prices;
    expect(prices?.get(1)! / prices?.get(2)!).toBeCloseTo((2.5 * 18) / 40);
  });

  it('nothing to compare with only one number, and no "lowest" when all are the same', () => {
    expect(sizeMeasure([size(1, '1 lb'), size(2, '60 capsules')])).toBeNull();
    const same = [size(1, 'Lemon', { size: '1 lb' }), size(2, 'Berry', { size: '1 lb' })];
    expect(measureText(sizeMeasure(same), same[0])).toBe('$10.00 per lb');
  });
});
