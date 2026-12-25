import { Router } from '@angular/router';

import { Deal } from './deal.model';
import { sitePath } from './site-path';
import { slugify } from './slugify';

/**
 * What an address needs to know about a product. A product sold in several sizes has one page for all of them, at the
 * lowest row id (since 25 Dec 2026; before that every size had a page of its own, and 1,457 US pages were 719
 * products). The page fields are missing only in an answer from an older backend, which can happen for a moment during
 * a deploy: the row then counts as its own page.
 */
export interface ProductLinkSource {
  productId: number;
  productName: string;
  pageProductId?: number;
  pageName?: string | null;
}

/** The id in the address of the product's page. */
export function productPageId(deal: ProductLinkSource): number {
  return deal.pageProductId ?? deal.productId;
}

/** The name of the product's page: without the size when it is sold in several. */
export function productPageName(deal: ProductLinkSource): string {
  return deal.pageName ?? deal.productName;
}

// Canonical path of a product page, in the same form as the sitemap and the
// canonical tag (see product-page-meta.ts, server.ts). The size is not in it:
// that is sizeFragment.
export function productPath(deal: ProductLinkSource): string {
  return `/product/${productPageId(deal)}/${slugify(productPageName(deal))}`;
}

/** The review page's path; one per product page, like productPath. */
export function reviewPath(deal: ProductLinkSource): string {
  return `/review/${productPageId(deal)}/${slugify(productPageName(deal))}`;
}

/**
 * The size within the page: "size-123", for /product/100/whey#size-123. Undefined for a product sold in one size.
 *
 * After the "#" on purpose: a browser never sends that part and a crawler drops it, so a card still opens its own size
 * while Google sees one page. As a query parameter every size would be an address to crawl again, which is what one
 * page per product put an end to.
 */
export function sizeFragment(deal: ProductLinkSource): string | undefined {
  return deal.pageName ? `size-${deal.productId}` : undefined;
}

// The same page as an href, with the size. productPath is a ROUTER path
// (RouterLink and router.navigate add the base href themselves); a hand-built
// href must carry it, or on the UK section the link would open the US page
// (see site-path.ts).
export function productHref(deal: ProductLinkSource): string {
  const fragment = sizeFragment(deal);
  return sitePath(productPath(deal)) + (fragment ? `#${fragment}` : '');
}

/** Where an outdated product address leads. */
export interface ProductMove {
  id: number;
  slug: string;
  fragment?: string;
}

/**
 * The right address for a product address that is out of date, or null when it is right already. Three kinds are: the
 * address of a size from before the sizes shared a page, one without a name (our emails link to /product/123), and one
 * with an old name because the product was renamed.
 */
export function productMove(deal: Deal, requestedId: number, requestedSlug: string | null): ProductMove | null {
  const slug = slugify(productPageName(deal));

  // The store no longer returns any size of this page, but a current page of
  // the same product exists (the store only changed its address): move there,
  // so the two pages don't compete in search results.
  if (deal.replacementProductId) return { id: deal.replacementProductId, slug };

  const id = productPageId(deal);
  // An empty slug (a name without letters or digits) never counts as wrong:
  // its empty segment would lead back to the same address, an endless loop.
  if (requestedId === id && (!slug || requestedSlug === slug)) return null;

  // The first two kinds name one size, so the visitor gets that size. The
  // third is the page's own address and may carry a "#size-…" the server can't
  // see; naming a size here would replace it.
  const namesSize = requestedId !== id || !requestedSlug;
  const onSale = deal.sizes?.some((size) => size.productId === requestedId);
  return { id, slug, ...(namesSize && onSale ? { fragment: `size-${requestedId}` } : {}) };
}

/** Goes to the right address. On the server this becomes a real redirect, which server.ts makes permanent (301). */
export function followProductMove(router: Router, section: '/product' | '/review', move: ProductMove): void {
  void router.navigate([section, move.id, ...(move.slug ? [move.slug] : [])], {
    replaceUrl: true,
    queryParamsHandling: 'preserve',
    ...(move.fragment ? { fragment: move.fragment } : { preserveFragment: true }),
  });
}

// Product cards MUST be real <a href> links. Search engines follow only real
// links and internal authority flows only through them; as <button> + JS
// clicks, product pages sat isolated in the link graph and were discovered
// only through the sitemap.
//
// The click behavior (opening the modal) must survive, though. This helper
// says whether the app or the browser handles the event: modified and middle
// clicks go to the browser so "open in new tab" works.
export function shouldHandleInApp(event: MouseEvent): boolean {
  return event.button === 0
    && !event.metaKey
    && !event.ctrlKey
    && !event.shiftKey
    && !event.altKey;
}
