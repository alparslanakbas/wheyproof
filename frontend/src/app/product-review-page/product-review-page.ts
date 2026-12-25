import { DOCUMENT, DecimalPipe, Location, isPlatformServer } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, PLATFORM_ID, RESPONSE_INIT, afterNextRender, computed, effect, inject, linkedSignal, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { of } from 'rxjs';
import { catchError } from 'rxjs/operators';

import { dedupeSameDaySamePrice, hoverAlign, nearestPointIndex, tooltipDateLabel } from '../core/chart-hover';
import { buildPageTitle, buildReviewDescription, formatPriceText } from '../core/meta-description';
import { buildProductFacts, buildProductJsonLdDescription, offerAvailability } from '../core/product-facts';
import { buildBreadcrumbJsonLd } from '../core/breadcrumb';
import { canonicalOrigin } from '../core/canonical-link';
import { CATEGORY_LABELS } from '../core/category-labels';
import { CategoryPriceStats } from '../core/category-price-stats.model';
import { Deal } from '../core/deal.model';
import { DealsService } from '../core/deals.service';
import { displayName } from '../core/display-name';
import { LatestRequest } from '../core/latest-request';
import { MARKET, formatWholePrice } from '../core/market';
import { PageMetaService, upsertJsonLdScript } from '../core/page-meta.service';
import { PricePipe } from '../core/price.pipe';
import { PricePoint } from '../core/price-history.model';
import { PriceHistoryService } from '../core/price-history.service';
import { followProductMove, productMove, productPageId, productPageName, productPath, reviewPath, sizeFragment } from '../core/product-link';
import { nameSizeInAddress, sizeIdFromFragment, sizeLabel, sizeToShow, sizeWord } from '../core/product-sizes';
import { formatRelativeTime } from '../core/relative-time';
import {
  PROTEIN_REFERENCE_GRAMS,
  pricePerServing,
  proteinRatioPercent,
  proteinReferenceCost,
} from '../core/value-metrics';
import { buildAreaPath, buildLinePath, toCoordinates } from '../core/spark-chart';
import { ProductSizes } from '../product-sizes/product-sizes';
import { SiteHeader } from '../site-header/site-header';
import { showNotFound } from '../core/not-found-navigation';

const CHART = { width: 640, height: 160, paddingY: 16 };
const HISTORY_DAYS = 30;
const SIMILAR_PRODUCTS_LIMIT = 4;
const BEST_VALUE_LIMIT = 3;
const CLOSEST_ALTERNATIVES_LIMIT = 2;

interface NutritionRow {
  label: string;
  value: string;
}

// Product review page.
// DELIBERATE LIMIT: we make NO subjective "we tested it, here's how it felt"
// claims; we have no hands-on experience. The analysis rests entirely on our
// own data (price history, nutrition facts, category position). Missing data
// is NOT hidden silently: every field the brand doesn't provide gets an
// honest note, so we don't look one-sided.
@Component({
  selector: 'app-product-review-page',
  imports: [PricePipe, DecimalPipe, RouterLink, SiteHeader, ProductSizes],
  templateUrl: './product-review-page.html',
})
export class ProductReviewPage implements OnInit {
  protected readonly displayName = displayName;
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dealsService = inject(DealsService);
  private readonly priceHistoryService = inject(PriceHistoryService);
  private readonly pageMeta = inject(PageMetaService);
  private readonly document = inject(DOCUMENT);
  private readonly location = inject(Location);
  private readonly destroyRef = inject(DestroyRef);
  private readonly responseInit = inject(RESPONSE_INIT, { optional: true });
  private readonly isServer = isPlatformServer(inject(PLATFORM_ID));

  protected readonly loading = signal(true);
  protected readonly loadError = signal(false);
  // One review per product page. A product sold in several sizes is reviewed
  // one size at a time, since price, history and value per serving are the
  // size's own.
  private readonly page = signal<Deal | null>(null);
  protected readonly sizes = computed(() => this.page()?.sizes ?? []);
  protected readonly title = computed(() => {
    const page = this.page();
    return page ? displayName(productPageName(page)) : '';
  });

  private readonly sizeFromAddress = signal<number | null>(null);
  private readonly pickedId = linkedSignal(() => this.sizeFromAddress());
  /** The size on screen; every number below is about this one. */
  protected readonly deal = computed(() => {
    const page = this.page();
    return page ? sizeToShow(page, this.pickedId()) : null;
  });
  /** "2 lb"; null for a product sold in one size, whose name says it. */
  protected readonly shownLabel = computed(() => {
    const deal = this.deal();
    return deal?.pageName ? displayName(sizeLabel(deal)) : null;
  });
  protected readonly shownWord = computed(() => (this.sizes().length > 1 ? sizeWord(this.sizes()) : 'product'));
  protected readonly productPath = productPath;
  protected readonly sizeFragment = sizeFragment;

  // A list built entirely from our own data, in place of the brand's copy;
  // see the note in core/product-facts.ts.
  protected readonly productFacts = computed(() => {
    const deal = this.deal();
    return deal ? buildProductFacts(deal) : [];
  });
  protected readonly points = signal<PricePoint[]>([]);
  protected readonly loadingHistory = signal(false);
  private readonly historyRequest = new LatestRequest();
  protected readonly categoryStats = signal<CategoryPriceStats | null>(null);
  protected readonly similarProducts = signal<Deal[]>([]);
  // "Best value per serving in this category": /api/best-value-per-serving
  // already returns items sorted by price per serving (the same endpoint as
  // the calculator); the current product is removed and the top 3 kept. It
  // answers "X vs Y" comparison intent on this page too, keeping the page
  // genuinely different and indexable.
  protected readonly bestValueInCategory = signal<Deal[]>([]);

  protected readonly chart = CHART;
  protected readonly historyDays = HISTORY_DAYS;

  protected readonly pricePerServing = computed(() => {
    const d = this.deal();
    return d ? pricePerServing(d) : null;
  });

  protected readonly nutritionRows = computed<NutritionRow[]>(() => {
    const json = this.deal()?.nutritionJson;
    if (!json) return [];
    try {
      const parsed = JSON.parse(json) as Record<string, string>;
      return Object.entries(parsed).map(([label, value]) => ({ label, value }));
    } catch {
      return [];
    }
  });

  // The product's position against the category average: a real price
  // difference in percent, not an invented "score".
  protected readonly categoryPricePosition = computed(() => {
    const d = this.deal();
    const stats = this.categoryStats();
    if (!d || !stats || stats.averagePrice <= 0) return null;

    const diffPercent = Math.round(((d.currentPrice - stats.averagePrice) / stats.averagePrice) * 100);
    return { diffPercent, isCheaper: diffPercent < 0 };
  });

  constructor() {
    effect(() => {
      const deal = this.deal();
      if (deal) untracked(() => this.loadHistory(deal.productId));
    });

    // After the first render, like deals-list.ts: the server never sees the
    // part after the "#", and hydration has to find what the server rendered.
    afterNextRender(() => {
      this.route.fragment
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe((fragment) => this.sizeFromAddress.set(sizeIdFromFragment(fragment)));
    });
  }

  ngOnInit(): void {
    this.route.paramMap.subscribe((params) => {
      const id = Number(params.get('id'));
      if (!Number.isInteger(id) || id <= 0) {
        showNotFound(this.router);
        return;
      }
      this.load(id, params.get('slug'));
    });
  }

  protected pickSize(size: Deal): void {
    this.pickedId.set(size.productId);
    nameSizeInAddress(this.location, size.productId);
  }

  private load(id: number, slug: string | null): void {
    this.loading.set(true);
    this.loadError.set(false);

    this.dealsService.getProductById(id).subscribe({
      next: (page) => {
        // An outdated address (a size's own from before the sizes shared a
        // page, a missing or old name) goes to the right one, as on the
        // product page; server.ts turns it into a 301 during SSR.
        const move = productMove(page, id, slug);
        if (move) {
          followProductMove(this.router, '/review', move);
          return;
        }
        // The effect above fetches the price history; the page shows once it is here.
        this.page.set(page);
        this.loadCategory(page);
      },
      error: (err: HttpErrorResponse) => {
        this.loading.set(false);
        // Same split as deals-list.ts: a product that really doesn't exist is
        // a 404, a temporary error a 503. Saying "gone" on a temporary
        // problem would do lasting harm.
        if (err.status === 404) {
          showNotFound(this.router);
          return;
        }
        this.loadError.set(true);
        if (this.responseInit) this.responseInit.status = 503;
      },
    });
  }

  private loadHistory(productId: number): void {
    this.loadingHistory.set(true);
    this.hoverIndex.set(null);
    const history = this.priceHistoryService.get(productId, HISTORY_DAYS).pipe(catchError(() => of({ points: [] as PricePoint[] })));
    this.historyRequest.run(history, {
      next: ({ points }) => {
        // Drop same-day/same-price repeats, or hover shows the same date over
        // and over (the same bug the modal had).
        this.points.set(dedupeSameDaySamePrice(points));
        this.loadingHistory.set(false);

        const deal = this.deal();
        if (!deal || !this.loading()) return;
        this.setMeta(deal, this.points().length);
        this.loading.set(false);
      },
    });
  }

  private loadCategory(page: Deal): void {
    this.bestValueInCategory.set([]);
    if (!page.category) return;

    // Both lists have one card per product, and this product's own may be among
    // them: ask for one more and leave it out.
    const others = (items: Deal[]) => items.filter((d) => productPageId(d) !== productPageId(page));

    this.dealsService.getCategoryPriceStats(page.category).subscribe((stats) => this.categoryStats.set(stats));
    this.dealsService
      .getAllProducts({ categories: [page.category], pageSize: SIMILAR_PRODUCTS_LIMIT + 1 })
      .subscribe((result) => this.similarProducts.set(others(result.items).slice(0, SIMILAR_PRODUCTS_LIMIT)));
    this.dealsService
      .getBestValuePerServing({ category: page.category, pageSize: BEST_VALUE_LIMIT + 1 })
      .subscribe({
        next: (result) => this.bestValueInCategory.set(others(result.items).slice(0, BEST_VALUE_LIMIT)),
        // With no serving data in the category the endpoint can return
        // 404; the section then stays hidden and the main content is
        // unaffected.
        error: () => this.bestValueInCategory.set([]),
      });
  }

  // Price per serving for any Deal (every row of the comparison tables),
  // with the same rules as the backend's ProductCards.
  protected pricePerServingFor(deal: Deal): number | null {
    return pricePerServing(deal);
  }

  // Cost of a fixed amount of protein, from the shared module
  // (core/value-metrics.ts): the comparison page uses the same function, so
  // the two pages can't show different numbers for the same product.
  protected readonly proteinReferenceGrams = PROTEIN_REFERENCE_GRAMS;

  protected proteinReferenceCostFor(deal: Deal): number | null {
    return proteinReferenceCost(deal);
  }

  // What share of a serving is protein: "how much of what you pay goes to
  // the active ingredient".
  protected proteinRatio(deal: Deal): number | null {
    return proteinRatioPercent(deal);
  }

  // When the per-serving table (bestValueInCategory) is empty (no category,
  // or no product in it with serving data), show at least a PRICE comparison
  // rather than a thin page. similarProducts is fetched by category without
  // requiring serving data; here it is sorted by price and the top 3 kept.
  protected readonly priceFallbackProducts = computed(() =>
    [...this.similarProducts()].sort((a, b) => a.currentPrice - b.currentPrice).slice(0, 3),
  );

  // Products in the same category CLOSEST IN PRICE to this one: a purely
  // numeric closeness, not a subjective "similar product" judgment.
  protected readonly closestAlternatives = computed(() => {
    const current = this.deal();
    if (!current) return [];
    return [...this.similarProducts()]
      .sort((a, b) => Math.abs(a.currentPrice - current.currentPrice) - Math.abs(b.currentPrice - current.currentPrice))
      .slice(0, CLOSEST_ALTERNATIVES_LIMIT);
  });

  // An alternative's difference from this product in one honest sentence:
  // only measurable differences (price, discount, price per serving), never
  // a subjective "better/worse".
  protected comparisonNote(alt: Deal): string {
    const current = this.deal();
    if (!current) return '';

    const parts: string[] = [];
    const priceDiff = alt.currentPrice - current.currentPrice;
    if (Math.abs(priceDiff) >= 1) {
      parts.push(priceDiff < 0 ? `${formatWholePrice(Math.abs(priceDiff))} cheaper` : `${formatWholePrice(priceDiff)} more expensive`);
    }

    const altPerServing = this.pricePerServingFor(alt);
    const currentPerServing = this.pricePerServingFor(current);
    if (altPerServing && currentPerServing && Math.abs(altPerServing - currentPerServing) >= 0.05) {
      parts.push(altPerServing < currentPerServing ? 'better value per serving' : 'more expensive per serving');
    }

    if (alt.discountPercent > 0 && current.discountPercent === 0) {
      parts.push(`${alt.discountPercent}% off right now`);
    }

    return parts.length > 0 ? parts.join(', ') : 'about the same price';
  }

  protected chartPath(): string {
    return buildLinePath(this.coordinates());
  }

  protected chartArea(): string {
    return buildAreaPath(this.coordinates(), CHART.height);
  }

  private coordinates(): [number, number][] {
    const pts = this.points();
    if (pts.length === 0) return [];
    const prices = pts.map((p) => p.price);
    return toCoordinates(pts, Math.min(...prices), Math.max(...prices), CHART);
  }

  // --- Chart interaction ---
  // The math is shared in core/chart-hover.ts: the same logic caused three
  // production bugs in the product modal, and a second copy would bring them back.
  protected readonly hoverIndex = signal<number | null>(null);

  protected readonly hoverInfo = computed(() => {
    const idx = this.hoverIndex();
    if (idx === null) return null;
    const coords = this.coordinates();
    const pts = this.points();
    if (idx >= coords.length || idx >= pts.length) return null;

    const [x, y] = coords[idx];
    return {
      x,
      y,
      align: hoverAlign(x, CHART.width),
      price: pts[idx].price,
      dateLabel: tooltipDateLabel(pts, idx),
    };
  });

  protected onChartMouseMove(event: MouseEvent): void {
    this.updateHover(event.currentTarget as SVGSVGElement, event.clientX);
  }

  protected onChartMouseLeave(): void {
    this.hoverIndex.set(null);
  }

  // mousemove doesn't fire on touch screens; touch events are bound so a
  // finger can follow the chart. touchend doesn't clear it on purpose: the
  // last value stays visible.
  protected onChartTouchMove(event: TouchEvent): void {
    const touch = event.touches[0];
    if (!touch) return;
    // Stop the page scrolling while on the chart.
    event.preventDefault();
    this.updateHover(event.currentTarget as SVGSVGElement, touch.clientX);
  }

  private updateHover(svg: SVGSVGElement, clientX: number): void {
    this.hoverIndex.set(nearestPointIndex(svg, clientX, this.coordinates(), CHART.width));
  }

  protected categoryLabel(slug: string | null): string {
    if (!slug) return '—';
    return CATEGORY_LABELS[slug] ?? slug;
  }

  protected lastChecked(): string {
    const d = this.deal();
    return d ? formatRelativeTime(d.scrapedAt) : '';
  }

  protected storeUrl(): string {
    const d = this.deal();
    return d ? this.priceHistoryService.goToStoreUrl(d.productId, d.storeUrl) : '#';
  }

  /** Counts the store click (see PriceHistoryService). */
  protected trackStoreClick(): void {
    const d = this.deal();
    if (d) this.priceHistoryService.trackStoreClick(d.productId);
  }

  private setMeta(deal: Deal, historyDays: number): void {
    const name = displayName(productPageName(deal));
    const path = reviewPath(deal);
    // No year in the title on purpose: a hard-coded year makes every title
    // look stale the following year, and Google reads dates elsewhere.
    const title = buildPageTitle(name, 'Review', deal.brandName);
    // A PRODUCT-SPECIFIC description: a searcher types the product name and
    // wants the price. The day count and discount claim only appear when
    // the data supports them (see core/meta-description.ts).
    const description = buildReviewDescription({
      // With its size: the price is that size's.
      displayName: displayName(deal.productName),
      priceText: formatPriceText(deal.currentPrice),
      discountPercent: deal.discountPercent,
      historyDays,
    });

    // noindex since 24 Nov 2026. Every product has one of these, written from its
    // price data and the store's description: not a review anyone tested, and a
    // second generated page per product. The site's impressions fell to almost
    // none on 25 Oct after Google read thousands of generated pair pages, and
    // its sister site fell the same way on 12 Nov after its translated product
    // pages; these pages get no impressions now, so keeping them out of the
    // index costs nothing. Visitors keep the page; links stay followed.
    this.pageMeta.set({
      title,
      description,
      canonicalPath: path,
      ogType: 'article',
      ogImage: deal.imageUrl ?? undefined,
      noIndex: true,
    });

    const origin = canonicalOrigin(this.document);
    const jsonLd = {
      '@context': 'https://schema.org',
      '@type': 'Product',
      name,
      sku: String(deal.productId),
      ...(deal.imageUrl ? { image: deal.imageUrl } : {}),
      brand: { '@type': 'Brand', name: deal.brandName },
      description: buildProductJsonLdDescription(deal),
      offers: {
        '@type': 'Offer',
        url: `${origin}${productPath(deal)}`,
        priceCurrency: MARKET.currency,
        price: deal.currentPrice.toFixed(2),
        ...offerAvailability(deal.inStock),
      },
      // No aggregateRating: the rating comes from the store's site, and Google
      // forbids marking up ratings taken from another site (see product-page-meta.ts).
      ...(this.nutritionRows().length > 0
        ? {
            additionalProperty: this.nutritionRows().map((r) => ({
              '@type': 'PropertyValue',
              name: r.label,
              value: r.value,
            })),
          }
        : {}),
    };
    upsertJsonLdScript(this.document, null, jsonLd);

    upsertJsonLdScript(
      this.document,
      null,
      buildBreadcrumbJsonLd(this.document, [
        { name: 'Home', path: '/' },
        ...(deal.category ? [{ name: this.categoryLabel(deal.category), path: `/category/${deal.category}` }] : []),
        { name: `${name} Review`, path },
      ]),
    );
  }
}
