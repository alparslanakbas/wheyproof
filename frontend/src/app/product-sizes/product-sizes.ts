import { Component, computed, input, output, signal } from '@angular/core';

import { Deal } from '../core/deal.model';
import { displayName } from '../core/display-name';
import { PricePipe } from '../core/price.pipe';
import { measureText, sizeLabel, sizeMeasure, sizeWord } from '../core/product-sizes';

// More than this and the list would push the price history off the screen.
// 6 of 794 US products and 9 of 439 UK ones are longer (25 Dec 2026); the
// longest, a whey with an amount per flavor, has 47.
const COLLAPSED_COUNT = 8;

/**
 * The sizes of a product as one choice, cheapest first, each with its own price and what a serving (or a pound) costs.
 * Picking one changes what the page around it shows; it isn't a link, because the sizes share one address.
 */
@Component({
  selector: 'app-product-sizes',
  imports: [PricePipe],
  templateUrl: './product-sizes.html',
})
export class ProductSizes {
  readonly sizes = input.required<Deal[]>();
  readonly selectedId = input.required<number>();
  readonly picked = output<Deal>();

  protected readonly showAll = signal(false);
  protected readonly word = computed(() => sizeWord(this.sizes()));

  // Every size is in the server's HTML; the ones past the limit are only
  // hidden, and the selected one never is.
  protected readonly rows = computed(() => {
    const sizes = this.sizes();
    const measure = sizeMeasure(sizes);
    return sizes.map((size, index) => ({
      size,
      label: displayName(sizeLabel(size)),
      measure: measureText(measure, size),
      hidden: !this.showAll() && index >= COLLAPSED_COUNT && size.productId !== this.selectedId(),
    }));
  });
  protected readonly hiddenCount = computed(() => this.rows().filter((row) => row.hidden).length);
}
