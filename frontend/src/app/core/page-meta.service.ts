import { DOCUMENT } from '@angular/common';
import { Injectable, inject } from '@angular/core';
import { Meta, Title } from '@angular/platform-browser';

import { canonicalOrigin, setAlternateLinks, setCanonicalLink } from './canonical-link';
import { MARKET } from './market';
import { clampDescription, clampTitle } from './meta-description';
import { SITE_NAME } from './site-identity';

// Open Graph wants the locale with an underscore ("en_US").
const OG_LOCALE = MARKET.locale.replace('-', '_');

export interface PageMetaOptions {
  title: string;
  description: string;
  canonicalPath: string;
  ogType?: string;
  ogImage?: string;
  // A share card (WhatsApp/X/Facebook) text DIFFERENT from the <title> Google
  // sees, e.g. a product page shared with its price while the <title> stays
  // price-free. Falls back to options.title.
  ogTitle?: string;
  // The page must stay out of search indexes (personal content, or a product
  // the store no longer returns).
  //
  // Without a value the service REWRITES the tag as `max-image-preview:large`.
  // That is required: in a single-page app a noindex added on one page would
  // otherwise linger on the next and drop normal pages from the index.
  noIndex?: boolean;
}

// Title/description/OG/canonical logic used to be copied by hand into ten
// pages, and five of them lost og:title/og:description on the way: shared
// links showed the home page's title. The OG fields are part of the options
// object here, so that class of bug can't come back. og:url, og:locale and the
// twitter:* tags are set on every page too; og:site_name is also static in
// index.html, but confirming it here guards against that tag being removed.
@Injectable({ providedIn: 'root' })
export class PageMetaService {
  private readonly titleService = inject(Title);
  private readonly metaService = inject(Meta);
  private readonly document = inject(DOCUMENT);

  set(options: PageMetaOptions): void {
    const origin = canonicalOrigin(this.document);
    const ogImage = options.ogImage ?? `${origin}/og-image.png`;
    // ogTitle is NOT clamped on purpose: share cards can show longer titles
    // than search results, and the price should be visible there.
    const ogTitle = options.ogTitle ?? options.title;

    // One safety net instead of fixing every page's template: pages added
    // later are covered too. Product and review pages also use
    // buildPageTitle, which keeps the brand tail more carefully. Titles up to
    // 118 and descriptions up to 238 characters were found; Google cuts both,
    // and rewrites overly long titles entirely.
    const title = clampTitle(options.title);
    const description = clampDescription(options.description);

    this.titleService.setTitle(title);
    this.metaService.updateTag({ name: 'description', content: description });
    this.metaService.updateTag({ property: 'og:title', content: ogTitle });
    this.metaService.updateTag({ property: 'og:description', content: description });
    this.metaService.updateTag({ property: 'og:type', content: options.ogType ?? 'website' });
    this.metaService.updateTag({ property: 'og:image', content: ogImage });
    this.metaService.updateTag({ property: 'og:url', content: `${origin}${options.canonicalPath}` });
    this.metaService.updateTag({ property: 'og:locale', content: OG_LOCALE });
    this.metaService.updateTag({ property: 'og:site_name', content: SITE_NAME });
    this.metaService.updateTag({ name: 'twitter:title', content: ogTitle });
    this.metaService.updateTag({ name: 'twitter:description', content: description });
    this.metaService.updateTag({ name: 'twitter:image', content: ogImage });

    // An indexable page gets the permission instead of no tag (2026-10-07): Google shows
    // large image previews (search and Discover) only with max-image-preview:large. One
    // tag written either way, so the previous page's noindex can't linger.
    this.metaService.updateTag({ name: 'robots', content: options.noIndex ? 'noindex, follow' : 'max-image-preview:large' });

    setCanonicalLink(this.document, options.canonicalPath);
    setAlternateLinks(this.document, options.canonicalPath, options.noIndex ?? false);
  }
}

// "Update if present, otherwise create" for a JSON-LD script tag. The element
// reference isn't kept here (some callers add and remove it as the selection
// changes); the caller keeps it and passes it back on the next call.
//
// Without a reference, the block with the same top-level @type is looked up (data-ld). Why (Oct 7, measured on
// the live sites): on hydration components are rebuilt in the browser with empty references, so a second block was
// appended next to the server-rendered one; every page had Organization, WebSite, BreadcrumbList and FAQPage twice.
// Google renders pages with JS, so a duplicated FAQPage/Product can count as a "duplicate field". A page has one
// block per top-level type (measured), so matching by type works without touching the call sites.
export function upsertJsonLdScript(document: Document, existingEl: HTMLScriptElement | null, data: unknown): HTMLScriptElement {
  const type = jsonLdType(data);
  let el = existingEl ?? (type ? document.head.querySelector<HTMLScriptElement>(`script[data-ld="${type}"]`) : null);
  if (!el) {
    el = document.createElement('script');
    el.type = 'application/ld+json';
    document.head.appendChild(el);
  }
  // Every time, not only when created: a product page's block changes type
  // (Product, or ProductGroup for one sold in several sizes).
  if (type) el.setAttribute('data-ld', type);
  // "<" is escaped: JSON.stringify leaves it as is and SSR writes <script>
  // content unescaped, so a scraped product name containing
  // "</script><script>..." closed the tag and ran the rest on the page, with
  // the admin's session since the admin panel shares the origin.
  // < is the same character in JSON; readers see no difference.
  el.textContent = JSON.stringify(data).replace(/</g, '\\u003c');
  return el;
}

/** Top-level "@type" (letters/digits only, so it is safe in a selector), or null: that block is new on every call, as before. */
function jsonLdType(data: unknown): string | null {
  const type = typeof data === 'object' && data !== null ? (data as Record<string, unknown>)['@type'] : null;
  return typeof type === 'string' && /^\w+$/.test(type) ? type : null;
}
