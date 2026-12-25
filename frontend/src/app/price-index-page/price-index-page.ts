import { DOCUMENT } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';

import { API_BASE_URL } from '../core/api.config';
import { brandSlug } from '../core/brand-slug';
import { buildBreadcrumbJsonLd } from '../core/breadcrumb';
import { canonicalOrigin } from '../core/canonical-link';
import { DealsService } from '../core/deals.service';
import { CURRENT_EDITION } from '../core/editions';
import { MARKET } from '../core/market';
import { PageMetaService, upsertJsonLdScript } from '../core/page-meta.service';
import {
  ALL_CATEGORIES,
  PriceIndex,
  PriceIndexPeriod,
  categoryName,
  monthName,
  previousMonthName,
  signed,
} from '../core/price-index';
import { SITE_NAME } from '../core/site-identity';
import { SiteHeader } from '../site-header/site-header';

/**
 * Monthly supplement price index. The numbers come from the backend (PriceIndexService): the usual price of the same
 * products against the month before, September 2026 = 100. The whole page is built from the data, no text has to be
 * written each month. Mirror of the Turkish site's /fiyat-endeksi, plus the brands behind each month's change.
 *
 * The Dataset markup and the CSV (CC BY 4.0) are for Google Dataset Search, where reporters and researchers look.
 */
@Component({
  selector: 'app-price-index-page',
  imports: [RouterLink, SiteHeader],
  templateUrl: './price-index-page.html',
})
export class PriceIndexPage implements OnInit {
  private readonly dealsService = inject(DealsService);
  private readonly pageMeta = inject(PageMetaService);
  private readonly document = inject(DOCUMENT);

  private readonly region = MARKET.regionAdjective ? `${MARKET.regionAdjective} ` : '';

  protected readonly index = signal<PriceIndex | null>(null);
  protected readonly loading = signal(true);
  protected readonly failed = signal(false);

  protected readonly latest = computed<PriceIndexPeriod | null>(() => this.index()?.months[0] ?? null);
  protected readonly all = computed(() => this.category(this.latest(), ALL_CATEGORIES));
  protected readonly protein = computed(() => this.category(this.latest(), 'protein-powder'));
  protected readonly hasBrokenChain = computed(() => this.latest()?.categories.some((c) => c.index === null) ?? false);

  /** One line per month: both indexes and the three brands that moved the month most. */
  protected readonly history = computed(() =>
    (this.index()?.months ?? []).map((m) => ({
      month: m.month,
      provisional: m.provisional,
      all: this.category(m, ALL_CATEGORIES)?.index ?? null,
      protein: this.category(m, 'protein-powder')?.index ?? null,
      brands: m.brands.slice(0, 3),
    })),
  );

  protected readonly heading = this.region ? `${this.region}supplement price index` : 'Supplement price index';
  protected readonly csvUrl = `${API_BASE_URL}/api/price-index.csv`;
  protected readonly monthName = monthName;
  protected readonly previousMonthName = previousMonthName;
  protected readonly signed = signed;
  protected readonly categoryName = categoryName;
  protected readonly brandSlug = brandSlug;

  ngOnInit(): void {
    this.setMeta(null);
    upsertJsonLdScript(
      this.document,
      null,
      buildBreadcrumbJsonLd(this.document, [
        { name: 'Home', path: '/' },
        { name: 'Price index', path: '/price-index' },
      ]),
    );

    this.dealsService.getPriceIndex().subscribe({
      next: (index) => {
        this.index.set(index);
        this.loading.set(false);
        this.setMeta(index.months[0] ?? null);
        upsertJsonLdScript(this.document, null, this.dataset(index));
      },
      error: () => {
        this.failed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected date(iso: string): string {
    return new Intl.DateTimeFormat(MARKET.locale, { day: 'numeric', month: 'long', year: 'numeric', timeZone: MARKET.timeZone }).format(
      new Date(iso),
    );
  }

  protected count(value: number): string {
    return value.toLocaleString(MARKET.locale);
  }

  protected oneDecimal(value: number): string {
    return value.toLocaleString(MARKET.locale, { minimumFractionDigits: 1, maximumFractionDigits: 1 });
  }

  private category(period: PriceIndexPeriod | null, slug: string) {
    return period?.categories.find((c) => c.category === slug) ?? null;
  }

  private setMeta(period: PriceIndexPeriod | null): void {
    const protein = this.category(period, 'protein-powder');
    this.pageMeta.set({
      title: period
        ? `${this.region}Protein Powder Price Index: ${monthName(period.month)} | ${SITE_NAME}`
        : `${this.region}Supplement Price Index | ${SITE_NAME}`,
      description:
        period && protein
          ? `${this.region ? `${this.region}protein` : 'Protein'} powder prices in ${monthName(period.month)}: ${signed(protein.changePercent)} compared with ` +
            `${previousMonthName(period.month)}. The same products every month, by category, with the brands behind the change.`
          : `How much ${this.region}supplement prices change from month to month: the same products every month, by category.`,
      canonicalPath: '/price-index',
    });
  }

  private dataset(index: PriceIndex): object {
    // Already carries the edition's own path (/uk).
    const origin = canonicalOrigin(this.document);
    const country = CURRENT_EDITION.label;
    const latest = (index.months[0]?.month ?? index.baseMonth).slice(0, 7);
    return {
      '@context': 'https://schema.org',
      '@type': 'Dataset',
      name: `${SITE_NAME} Supplement Price Index, ${country}`,
      description:
        `Monthly price change of sports supplements sold online in the ${country}: the usual price of the same products ` +
        'against the month before, geometric mean (Jevons), by category. September 2026 = 100.',
      url: `${origin}/price-index`,
      license: 'https://creativecommons.org/licenses/by/4.0/',
      isAccessibleForFree: true,
      creator: { '@type': 'Organization', name: SITE_NAME, url: origin },
      temporalCoverage: `${index.baseMonth.slice(0, 7)}/${latest}`,
      spatialCoverage: { '@type': 'Place', name: country },
      variableMeasured: ['Price index (September 2026 = 100)', 'Monthly price change (%)'],
      distribution: [{ '@type': 'DataDownload', encodingFormat: 'text/csv', contentUrl: this.csvUrl }],
    };
  }
}
