export interface Deal {
  productId: number;
  productName: string;
  // The product page this row belongs to. A store sells one product in several
  // sizes, each its own row with its own price history; they share one page, at
  // the lowest row id. Missing only in an answer from an older backend (see
  // product-link.ts).
  pageProductId?: number;
  /** The product's name without the size; null when it is sold in one size. */
  pageName?: string | null;
  // Only from the single-product endpoint: the sizes on sale, cheapest first.
  // Null for a product sold in one size, empty when the store no longer
  // returns any of them.
  sizes?: Deal[] | null;
  // Only in lists, which show a product once with one of its sizes: how many
  // are on sale, and their lowest and highest price. Null for one size.
  sizeCount?: number | null;
  lowestSizePrice?: number | null;
  highestSizePrice?: number | null;
  productUrl: string;
  imageUrl: string | null;
  category: string | null;
  size: string | null;
  flavor: string | null;
  // Could it be bought at the store at the last check?
  //
  // null = "this source doesn't report stock"; must NOT be confused with
  // false. Counting the unknown as "in stock" would be invented data.
  inStock: boolean | null;
  // The store that SELLS the product; null means the brand's own site. For
  // retailer sources the brand (maker) and the seller differ: a product shows
  // under "Elev8" but is sold by bodybuilding.com.
  seller: string | null;
  // The store address with the affiliate code added. "Go to store" links here
  // directly, with no /go/{id} redirect in between: in an installed PWA that
  // redirect broke the back button.
  storeUrl: string | null;
  // When this page is a copy of ANOTHER product page, the main page's id.
  // Stores publish the same product at several addresses; the pages are
  // identical, so Google counted them as duplicates. When set, the canonical
  // points to the main page. NULL = this is the main page.
  canonicalProductId: number | null;
  servingSizeGrams: number | null;
  // Servings per package as the brand states it directly.
  servingsPerPackage: number | null;
  // The store's own product description, when it provides one; otherwise null.
  description: string | null;
  // The nutrition table as normalized JSON ({"Protein": "24 g", ...}), only
  // when the brand provides it reliably.
  nutritionJson: string | null;
  proteinPerServingGrams: number | null;
  brandName: string;
  currentPrice: number;
  referencePrice: number;
  discountPercent: number;
  storeOldPrice: number | null;
  storeDiscountPercent: number | null;
  scrapedAt: string;
  isAtThirtyDayLow: boolean;
  /** Tracking start if today's price is the lowest since then (backend TrackedLow); null otherwise. */
  lowestSince?: string | null;
  // The customer rating on the store's OWN site; not our review, and labeled
  // that way in the UI. Only set for stores that collect reviews. Not
  // comparable across stores (each uses its own review system), so ranking
  // uses the review count, not the rating.
  ratingValue: number | null;
  ratingCount: number | null;
  // Only from the single-product endpoint; lists already hide frozen
  // records, so there these keep their defaults. isStale is about this row;
  // the page is out of date only when none of its sizes is on sale.
  isStale?: boolean;
  replacementProductId?: number | null;
  // Only from the single-product endpoint: whether any size of the product has
  // had more than one price. The product page asks to be indexed only when it
  // has (4 Dec 2026, see the backend's DealDto.PriceMoved).
  priceMoved?: boolean;
}
