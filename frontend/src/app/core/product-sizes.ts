import { Location } from '@angular/common';

import { Deal } from './deal.model';
import { displayName } from './display-name';
import { formatPrice } from './market';
import { isBox, packageGrams } from './package-size';
import { ProductLinkSource, productPageName } from './product-link';
import { PRICE_UNIT, unitPrice } from './unit-price';
import { pricePerServing } from './value-metrics';

/** The size named in an address ("size-123", see sizeFragment); null for anything else. */
export function sizeIdFromFragment(fragment: string | null): number | null {
  const match = /^size-([1-9]\d*)$/.exec(fragment ?? '');
  return match ? Number(match[1]) : null;
}

/**
 * Names the picked size in the address, so a reload or a copied link opens it.
 *
 * Not a router navigation: the product window counts those to know whether closing it can go back (see closeDeal in
 * deals-list.ts), and picking a size isn't a step the back button should undo.
 */
export function nameSizeInAddress(location: Location, productId: number): void {
  location.replaceState(`${location.path()}#size-${productId}`, '', location.getState());
}

/** The size a product page opens with: the one the address names, otherwise the page's own row, or one in stock. */
export function sizeToShow(page: Deal, namedId: number | null): Deal {
  const sizes = page.sizes ?? [];
  const own = sizes.find((size) => size.productId === page.productId);
  return (
    sizes.find((size) => size.productId === namedId) ??
    (own && own.inStock !== false ? own : sizes.find((size) => size.inStock !== false)) ??
    own ??
    sizes[0] ??
    page
  );
}

/** A product on a card. The season page's answer doesn't have the optional part. */
type CardProduct = ProductLinkSource &
  Partial<Pick<Deal, 'size' | 'flavor' | 'sizeCount' | 'lowestSizePrice' | 'highestSizePrice'>>;

/** What tells a size apart: its name without the product's ("Whey - 5 lb" is "5 lb"). */
export function sizeLabel(size: CardProduct): string {
  const prefix = `${size.pageName} - `;
  if (size.pageName && size.productName.startsWith(prefix)) return size.productName.slice(prefix.length);
  return size.size ?? size.productName;
}

/** A list has one card per product, so the card's title leaves the size out. */
function cardTitle(deal: CardProduct): string {
  return displayName(productPageName(deal));
}

/** The size on the card, which is the one its price belongs to. Null when there is nothing to add to the title. */
function cardSize(deal: CardProduct): string | null {
  if (!deal.pageName) return [deal.size, deal.flavor].filter(Boolean).join(' · ') || null;
  const label = sizeLabel(deal);
  return label === deal.pageName ? null : label;
}

/** "7 options, $13.97–$25.97": the card stands for that many. Null for a product on sale in one size. */
function cardOptions(deal: CardProduct): string | null {
  const { sizeCount, lowestSizePrice, highestSizePrice } = deal;
  if (!sizeCount || lowestSizePrice == null || highestSizePrice == null) return null;
  const [lowest, highest] = [formatPrice(lowestSizePrice), formatPrice(highestSizePrice)];
  return `${sizeCount} options${lowest === highest ? '' : `, ${lowest}–${highest}`}`;
}

/** The three in one field, so a component exposes them to its template with a single line (like TRACKED_LOW). */
export const PRODUCT_CARD = { title: cardTitle, size: cardSize, options: cardOptions };

/** "size" only when every one has its own package size. Flavors, strengths and bundles are options. */
export function sizeWord(sizes: Deal[]): 'size' | 'option' {
  const packages = new Set(sizes.map((size) => size.size));
  return packages.size === sizes.length && !packages.has(null) ? 'size' : 'option';
}

/** The same price measure for the sizes that have one, by product id. */
export interface SizeMeasure {
  unit: string;
  prices: Map<number, number>;
  lowest: number;
}

// "2-Pack", "10 Bars": the package size read from such a name can be one piece,
// not what the price buys. A box read as a box ("12 x 48 g") is fine.
const SEVERAL_PIECES = /\d\s*[x×]|[x×]\s*\d|\b(?:packs?|cases?|box(?:es)?|bars?|bottles?|cans?|sachets?)\b/i;
const ONE_PIECE = /^1 \w+ [x×] /i;

/**
 * What makes the sizes comparable: the price per serving, or per pound (UK: kilogram) when fewer of them state their
 * servings. ONE measure for the whole list, since "$1.10 per serving" next to "$9.80 per lb" can't be compared, and
 * none when only one size has a number. A size without data stays without one.
 */
export function sizeMeasure(sizes: Deal[]): SizeMeasure | null {
  const perServing = new Map<number, number>();
  const perWeight = new Map<number, number>();

  for (const size of sizes) {
    const label = sizeLabel(size);
    const severalPieces = !isBox(size.size) && !ONE_PIECE.test(label) && SEVERAL_PIECES.test(label);
    const serving = severalPieces && !size.servingsPerPackage ? null : pricePerServing(size);
    if (serving !== null) perServing.set(size.productId, serving);

    const grams = severalPieces ? null : packageGrams(size.size);
    if (grams !== null) perWeight.set(size.productId, unitPrice((size.currentPrice / grams) * 1000));
  }

  const [unit, prices] = perServing.size >= perWeight.size ? ['serving', perServing] as const : [PRICE_UNIT.label, perWeight] as const;
  return prices.size > 1 ? { unit, prices, lowest: Math.min(...prices.values()) } : null;
}

/** "$0.42 per serving", with "(lowest)" on the size that has it; null for a size without the measure. */
export function measureText(measure: SizeMeasure | null, size: Deal): string | null {
  const price = measure?.prices.get(size.productId);
  if (!measure || price === undefined) return null;
  // Compared as shown: two sizes that both read "$0.42" are both the lowest.
  const text = formatPrice(price);
  const isLowest = text === formatPrice(measure.lowest) && new Set([...measure.prices.values()].map(formatPrice)).size > 1;
  return `${text} per ${measure.unit}${isLowest ? ' (lowest)' : ''}`;
}
