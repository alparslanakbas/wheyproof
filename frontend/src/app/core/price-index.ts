import { CATEGORY_LABELS } from './category-labels';
import { MARKET } from './market-config';

// Monthly price index (backend PriceIndexService). Months run from newest to oldest; the index is chained from
// September 2026 = 100 and null where the chain is broken.
export interface PriceIndexCategory {
  category: string;
  index: number | null;
  changePercent: number;
  productCount: number;
  brandCount: number;
  risenPercent: number;
  fallenPercent: number;
  excludedSizeCount: number;
}

/** One of the brands that moved the month most; `effectPoints` is its part of the change over all categories. */
export interface PriceIndexBrand {
  brandName: string;
  changePercent: number;
  effectPoints: number;
  productCount: number;
  risenCount: number;
  fallenCount: number;
}

export interface PriceIndexPeriod {
  /** "2026-10-01" */
  month: string;
  provisional: boolean;
  computedAt: string;
  categories: PriceIndexCategory[];
  brands: PriceIndexBrand[];
}

export interface PriceIndex {
  baseMonth: string;
  months: PriceIndexPeriod[];
}

/** The row that covers every category together (backend PriceIndexMonth.AllCategories). */
export const ALL_CATEGORIES = 'all';

// "2026-10-01" is a calendar day, not a moment: read in UTC, or New York would show the month before.
function format(month: string, options: Intl.DateTimeFormatOptions, monthsBack = 0): string {
  const [year, index] = month.split('-').map(Number);
  return new Intl.DateTimeFormat(MARKET.locale, { ...options, timeZone: 'UTC' }).format(
    new Date(Date.UTC(year, index - 1 - monthsBack, 1)),
  );
}

/** "2026-10-01" → "October 2026" */
export function monthName(month: string): string {
  return format(month, { month: 'long', year: 'numeric' });
}

/** The month before, without its year: "2027-01-01" → "December" (as in "compared with December"). */
export function previousMonthName(month: string): string {
  return format(month, { month: 'long' }, 1);
}

/** "+1.41%", "−0.01%", "0.00%", with a real minus sign. */
export function signed(value: number, digits = 2, unit = '%'): string {
  const text = Math.abs(value).toLocaleString(MARKET.locale, { minimumFractionDigits: digits, maximumFractionDigits: digits });
  return `${value > 0 ? '+' : value < 0 ? '−' : ''}${text}${unit}`;
}

export function categoryName(category: string): string {
  return category === ALL_CATEGORIES ? 'All categories' : (CATEGORY_LABELS[category] ?? category);
}
