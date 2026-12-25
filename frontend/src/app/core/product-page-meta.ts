import { BreadcrumbItem } from './breadcrumb';
import { CATEGORY_LABELS } from './category-labels';
import { Deal } from './deal.model';
import { displayName } from './display-name';
import { MARKET } from './market';
import { buildPageTitle, buildProductDescription, formatPriceText } from './meta-description';
import { PageMetaOptions } from './page-meta.service';
import { buildProductJsonLdDescription, offerAvailability } from './product-facts';
import { productPageId, productPageName } from './product-link';
import { sizeWord } from './product-sizes';
import { SITE_NAME } from './site-identity';
import { slugify } from './slugify';

// What a product page tells search engines and share cards. It is about the
// PAGE, not the size being looked at: a crawler never sees which size that is,
// and Google wants the markup to stay the same when a visitor picks another.

/** The page's address in the canonical tag. A duplicate record points at the MAIN page: same name, other id. */
function canonicalPath(page: Deal): string {
  return `/product/${page.canonicalProductId ?? productPageId(page)}/${slugify(productPageName(page))}`;
}

function priceRange(sizes: Deal[]): string {
  const prices = sizes.map((size) => size.currentPrice);
  const [low, high] = [Math.min(...prices), Math.max(...prices)].map(formatPriceText);
  return low === high ? low : `${low} to ${high}`;
}

export function productPageMeta(page: Deal): PageMetaOptions {
  const name = displayName(productPageName(page));
  const sizes = page.sizes ?? [];
  const shown = sizes.length === 1 ? sizes[0] : page;
  const priceText = sizes.length > 1 ? priceRange(sizes) : formatPriceText(shown.currentPrice);

  return {
    // NO price in the title on purpose: prices change several times a day,
    // and rewriting the title each time makes Google keep re-fetching the
    // snippet. The price stays in the description, the JSON-LD Offer and the
    // share card title (ogTitle). A long name gets the short suffix "Price",
    // so the end of the name isn't the part that is cut (see buildPageTitle).
    title: buildPageTitle(name, 'Price & Price History', page.brandName, 'Price'),
    ogTitle: `${name} Price: ${priceText} | ${page.brandName} — ${SITE_NAME}`,
    description:
      sizes.length > 1
        ? sizesDescription(name, sizes, priceText)
        : buildProductDescription({
            displayName: name,
            brandName: page.brandName,
            priceText,
            discountPercent: shown.discountPercent,
            description: shown.description,
          }),
    canonicalPath: canonicalPath(page),
    // og:type 'product' needs catalog fields we do not fill; the product
    // signal is the JSON-LD below.
    ogType: 'website',
    ogImage: page.imageUrl ?? undefined,
    // Out of the index, the page still working: a product the store stopped
    // returning in every size (no list links to it any more), and one whose
    // price hasn't moved yet in any size (4 Dec 2026: a flat line beside the
    // store's own page; it joins the index on its own once a price changes).
    noIndex: (page.sizes ? page.sizes.length === 0 : page.isStale === true) || page.priceMoved === false,
  };
}

/** The search result text of a product sold in several sizes: how many, what they cost, and which are real drops. */
function sizesDescription(name: string, sizes: Deal[], priceText: string): string {
  const drops = sizes.filter((size) => size.discountPercent > 0).length;
  const facts =
    `${name} comes in ${sizes.length} ${sizeWord(sizes)}s, ${priceText} today.` +
    (drops > 0 ? ` ${drops} of them ${drops === 1 ? 'is' : 'are'} really below the usual price.` : '');
  const full = `${facts} Track the price history of each on ${SITE_NAME}.`;
  // Google cuts descriptions around 155 characters; the facts matter more than the site's own line.
  return full.length > 155 ? facts : full;
}

/** Home › category › product, for the search result's breadcrumb. */
export function productPageTrail(page: Deal): BreadcrumbItem[] {
  return [
    { name: 'Home', path: '/' },
    ...(page.category
      ? [{ name: CATEGORY_LABELS[page.category] ?? page.category, path: `/category/${page.category}` }]
      : []),
    // Same (display) name as the Product schema; raw names are all caps at some stores ("GOLD
    // STANDARD 100% WHEY®"; SEO audit, item 11).
    { name: displayName(productPageName(page)), path: canonicalPath(page) },
  ];
}

/**
 * The page's schema.org markup: a Product with its Offer, or a ProductGroup with a Product per size. Not one Product
 * with an AggregateOffer: Google reserves that for several sellers of one item ("Don't use AggregateOffer to describe
 * a set of product variants").
 *
 * NO aggregateRating, on purpose (2026-10-06). Our rating is the store's own customer rating, and Google forbids
 * marking up ratings taken from another site; the penalty is losing rich results altogether. The rating stays on the
 * page as text.
 */
export function productPageJsonLd(page: Deal, origin: string): object {
  const name = displayName(productPageName(page));
  const url = `${origin}${canonicalPath(page)}`;
  const sizes = page.sizes ?? [];
  const common = {
    ...(page.imageUrl ? { image: page.imageUrl } : {}),
    brand: { '@type': 'Brand', name: page.brandName },
  };

  if (sizes.length < 2) {
    const deal = sizes[0] ?? page;
    return {
      '@context': 'https://schema.org',
      '@type': 'Product',
      name,
      sku: String(deal.productId),
      ...common,
      // Written from our own measurements, not the brand's marketing copy.
      description: buildProductJsonLdDescription(deal),
      offers: offer(deal, url),
    };
  }

  const word = sizeWord(sizes);
  const kind = page.category ? `${(CATEGORY_LABELS[page.category] ?? page.category).toLowerCase()} product` : 'product';
  return {
    '@context': 'https://schema.org',
    '@type': 'ProductGroup',
    name,
    productGroupID: String(productPageId(page)),
    url,
    ...common,
    description: `A ${kind} by ${page.brandName} in ${sizes.length} ${word}s. ${SITE_NAME} measures the price history of each regularly.`,
    // Only what really sets them apart: flavors and bundles are "options" to us, and schema.org has no word for that.
    ...(word === 'size' ? { variesBy: ['https://schema.org/size'] } : {}),
    hasVariant: sizes.map((size) => ({
      '@type': 'Product',
      name: displayName(size.productName),
      sku: String(size.productId),
      ...(size.imageUrl ? { image: size.imageUrl } : {}),
      ...(size.size ? { size: size.size } : {}),
      // On a duplicate the address is the main page's, which doesn't know this page's sizes.
      offers: offer(size, page.canonicalProductId ? url : `${url}#size-${size.productId}`),
    })),
  };
}

// "availability" only when the store reported stock (inStock is three-state):
// claiming "InStock" without data is worse than leaving the field out, but a
// known value is what Search Console asked for (2026-09-15, non-critical).
function offer(deal: Deal, url: string): object {
  return {
    '@type': 'Offer',
    url,
    priceCurrency: MARKET.currency,
    price: deal.currentPrice.toFixed(2),
    ...offerAvailability(deal.inStock),
  };
}
