import {
  AngularNodeAppEngine,
  createNodeRequestHandler,
  isMainModule,
  writeResponseToNodeResponse,
} from '@angular/ssr/node';
import express from 'express';
import { join } from 'node:path';

import { brandSlug } from './app/core/brand-slug';
import { comparableBrandSlugs } from './app/core/brand-comparison-index';
import { API_BASE_URL } from './app/core/api.config';
import {
  CONNECTION_RETRY,
  INTERNAL_API_HEADERS,
  connectionNotEstablished,
  toInternalApiUrl,
} from './app/core/internal-api';
import { CURRENT_EDITION, listedEditions } from './app/core/editions';
import { BASE_PATH } from './app/core/site-path';
import { slugify } from './app/core/slugify';
import { ssrCacheKey } from './app/core/ssr-cache-key';
import { BODY_CALCULATORS } from './app/core/body-calculators';
import { SUPPLEMENT_DOSAGES } from './app/core/supplement-dosages';
import { FINDER_PATH, SUPPLEMENT_GOALS } from './app/core/supplement-goals';

const browserDistFolder = join(import.meta.dirname, '../browser');

// The sitemap and /go also reach the API over the Docker network (see core/internal-api.ts).
const INTERNAL_API_BASE = process.env['API_INTERNAL_URL'] || null;

// During a deploy the backend refuses connections for a few seconds; a request
// is retried only if it never reached the backend (see core/internal-api.ts).
const apiFetch = async (path: string, init: RequestInit = {}): Promise<Response> => {
  const url = toInternalApiUrl(`${API_BASE_URL}${path}`, INTERNAL_API_BASE);
  const options: RequestInit = {
    ...init,
    headers: { ...(INTERNAL_API_BASE ? INTERNAL_API_HEADERS : {}), ...(init.headers as Record<string, string> | undefined) },
  };
  for (let attempt = 0; ; attempt++) {
    try {
      return await fetch(url, options);
    } catch (error) {
      if (attempt >= CONNECTION_RETRY.count || !connectionNotEstablished(error)) throw error;
      await new Promise((done) => setTimeout(done, CONNECTION_RETRY.delayMs));
    }
  }
};

// The sitemap and robots.txt always use this fixed origin, never the
// request's Host header: built from the Host, any other hostname that reaches
// this server would announce its own sitemap, and crawlers can index that
// copy regardless of the canonical <link>.
const CANONICAL_HOST = 'www.wheyproof.com';
const CANONICAL_ORIGIN = `https://${CANONICAL_HOST}`;

// THE UK SECTION IS THIS SAME SERVER, built with baseHref /uk/ (angular.json
// "uk") and run as a second instance. Caddy passes /uk/* through WITHOUT
// stripping the prefix, so every route this server owns sits under BASE_PATH:
// the static files, the sitemap, /go and the page render itself. BASE_PATH is
// '' on the US site, so its routes are exactly what they were.
const EDITION_ORIGIN = `${CANONICAL_ORIGIN}${BASE_PATH}`;

// An edition that isn't ready to be indexed yet (the UK section while its
// catalog fills) is served with noindex on every response. Crawlers can still
// fetch it, which is what lets the header work. "Ready" is the edition's
// `listed` flag in core/editions.ts, the same switch that shows it in the
// country switcher, adds its hreflang links and its sitemap to robots.txt: one
// flag opens an edition, so no part of an opening can be forgotten.
// SITE_NOINDEX=1 still forces noindex on top of it (a staging copy, say).
const SITE_NOINDEX = process.env['SITE_NOINDEX'] === '1' || !CURRENT_EDITION.listed;

const app = express();
// TLS ends at the proxy in front of us and requests arrive as plain HTTP;
// without this req.protocol is always "http" (X-Forwarded-Proto ignored).
app.set('trust proxy', true);

// Proxy headers can come from the CLIENT: Cloudflare passes X-Forwarded-Host
// through and Caddy, which trusts Cloudflare, leaves it alone. With trust proxy
// on, req.hostname reads it, so a forged value made robots.txt answer
// "Disallow: /" and pages carry noindex, in a response marked cacheable for
// 4 hours (measured on the live site, 2026-09-25). Angular's SSR engine can
// also build the request URL from Forwarded / X-Forwarded-Host / -Port.
// Nothing in our chain sets these legitimately and Host itself is right
// (Cloudflare only forwards our own domains), so X-Forwarded-Host is
// overwritten with Host and the other two are dropped.
app.use((req, _res, next) => {
  const host = req.headers.host;
  if (host) req.headers['x-forwarded-host'] = host;
  else delete req.headers['x-forwarded-host'];
  delete req.headers['forwarded'];
  delete req.headers['x-forwarded-port'];
  next();
});

// Every request from a host OTHER than the canonical one gets a noindex
// header: not just the sitemap and robots, but every page Angular SSR
// renders. The goal is that no second copy of the site gets indexed.
app.use((req, res, next) => {
  if (SITE_NOINDEX || (req.hostname || '').toLowerCase() !== CANONICAL_HOST) {
    res.setHeader('X-Robots-Tag', 'noindex, nofollow');
  }
  next();
});

const angularApp = new AngularNodeAppEngine();

interface SitemapEntry {
  id: number;
  name: string;
  // When the content last really changed (NOT the last scrape); see
  // Product.ContentUpdatedAt.
  lastModifiedAt: string;
  hasReviewContent: boolean;
  // The product has had more than one price: only then is its page indexed.
  priceMoved: boolean;
}

interface FilterOptions {
  brands: string[];
  categories: string[];
}

interface ArticleSitemapEntry {
  slug: string;
  publishedAt: string;
}

interface BrandCategoryPair {
  brandName: string;
  category: string;
  productCount: number;
}

// A brand × category page enters the sitemap only with enough products. A
// page with 1-2 products is "thin content" to Google, exactly what we want
// to avoid. The page itself stays reachable; it just isn't offered for
// crawling.
const MIN_PRODUCTS_FOR_SITEMAP = 3;

// The sitemap grows with the catalog, so it can't be a static file: the raw
// data comes from the backend (/api/products/sitemap) and becomes XML here.
//
// SPLIT BY PAGE TYPE (2026-10-07). Search Console reports indexing per
// sitemap; with everything in one file, "which page type does Google leave
// out?" had no answer. /sitemap.xml is now an index of the parts: the address
// is unchanged, so the Search Console/Bing registrations and robots.txt keep
// working, and the URLs inside are exactly the same. Brand pages and brand ×
// category pages are separate parts because they perform very differently.
const SITEMAP_PARTS = [
  'products',
  'flat-products',
  'reviews',
  'brands',
  'brand-categories',
  'categories',
  'comparisons',
  'guides',
  'pages',
] as const;
type SitemapPart = (typeof SITEMAP_PARTS)[number];

// Parts still served at their address but left out of the index. The review
// pages say noindex since 24 Nov 2026 (see product-review-page.ts): Google
// drops one only after crawling it again, and since the 25 Oct drop it crawls
// the site far less. It already knows /sitemap-reviews.xml, so the part keeps
// answering, with every page dated the day it turned noindex, to ask for that
// crawl sooner. Remove it (and this list) once the reviews have left the index.
//
// flat-products, the same way: the product pages whose price hasn't moved say
// noindex since 4 Dec 2026 (deals-list.ts). Its address is new, so it has to
// be submitted in Search Console to be read.
const UNLISTED_PARTS: readonly SitemapPart[] = ['reviews', 'flat-products'];
const REVIEWS_NOINDEX_SINCE = '2026-11-24T00:00:00.000Z';
const FLAT_PRODUCTS_NOINDEX_SINCE = '2026-12-04T00:00:00.000Z';

interface SitemapPartContent {
  urls: string;
  // The index's <lastmod>: the newest content change in the part; absent when unknown.
  lastmod: number | null;
}

function newest(dates: string[]): number | null {
  let latest: number | null = null;
  for (const date of dates) {
    const ms = new Date(date).getTime();
    if (!Number.isNaN(ms) && (latest === null || ms > latest)) latest = ms;
  }
  return latest;
}

async function sitemapParts(origin: string): Promise<Record<SitemapPart, SitemapPartContent>> {
  const [productsResponse, filtersResponse, articlesResponse, pairsResponse] = await Promise.all([
    apiFetch('/api/products/sitemap'),
    apiFetch('/api/filters'),
    apiFetch('/api/articles'),
    apiFetch('/api/brand-category-pairs'),
  ]);
  const products = (await productsResponse.json()) as SitemapEntry[];
  const filters = (await filtersResponse.json()) as FilterOptions;
  const articles = (await articlesResponse.json()) as ArticleSitemapEntry[];
  const brandCategoryPairs = (await pairsResponse.json()) as BrandCategoryPair[];

  // Only the product pages that ask to be indexed: their price has moved.
  const movedProducts = products.filter((p) => p.priceMoved);
  const productUrls = movedProducts
    .map(
      (p) =>
        `<url><loc>${origin}/product/${p.id}/${slugify(p.name)}</loc><lastmod>${new Date(p.lastModifiedAt).toISOString()}</lastmod><changefreq>daily</changefreq><priority>0.8</priority></url>`,
    )
    .join('');
  const flatProductUrls = products
    .filter((p) => !p.priceMoved)
    .map(
      (p) =>
        `<url><loc>${origin}/product/${p.id}/${slugify(p.name)}</loc><lastmod>${FLAT_PRODUCTS_NOINDEX_SINCE}</lastmod></url>`,
    )
    .join('');

  // Review pages: only products with a real content source (brand
  // description or nutrition table; see backend HasReviewContent). The
  // page is open for other products too, but not offered as thin content.
  const reviewUrls = products
    .filter((p) => p.hasReviewContent)
    .map(
      (p) =>
        `<url><loc>${origin}/review/${p.id}/${slugify(p.name)}</loc><lastmod>${REVIEWS_NOINDEX_SINCE}</lastmod><changefreq>weekly</changefreq><priority>0.6</priority></url>`,
    )
    .join('');

  // Brand pages, aimed at "[brand] coupon code" searches.
  const brandUrls = filters.brands
    .map(
      (brand) =>
        `<url><loc>${origin}/brand/${brandSlug(brand)}</loc><changefreq>daily</changefreq><priority>0.9</priority></url>`,
    )
    .join('');

  // Brand × category intersections, for searches like "optimum nutrition
  // protein powder price". Only pairs with enough products; the list comes
  // from the backend and needs no hand maintenance.
  const brandCategoryUrls = brandCategoryPairs
    .filter((pair) => pair.productCount >= MIN_PRODUCTS_FOR_SITEMAP)
    .map(
      (pair) =>
        `<url><loc>${origin}/brand/${brandSlug(pair.brandName)}/${pair.category}</loc><changefreq>daily</changefreq><priority>0.7</priority></url>`,
    )
    .join('');

  // Category pages, plus /categories, the index listing all of them.
  const categoryUrls =
    `<url><loc>${origin}/categories</loc><changefreq>weekly</changefreq><priority>0.6</priority></url>` +
    filters.categories
      .map(
        (category) =>
          `<url><loc>${origin}/category/${category}</loc><changefreq>daily</changefreq><priority>0.8</priority></url>`,
      )
      .join('');

  const legalUrls =
    `<url><loc>${origin}/privacy</loc><changefreq>monthly</changefreq><priority>0.3</priority></url>` +
    `<url><loc>${origin}/cookies</loc><changefreq>monthly</changefreq><priority>0.3</priority></url>` +
    `<url><loc>${origin}/terms</loc><changefreq>monthly</changefreq><priority>0.3</priority></url>` +
    `<url><loc>${origin}/how-it-works</loc><changefreq>monthly</changefreq><priority>0.5</priority></url>` +
    `<url><loc>${origin}/about</loc><changefreq>monthly</changefreq><priority>0.5</priority></url>` +
    `<url><loc>${origin}/contact</loc><changefreq>monthly</changefreq><priority>0.4</priority></url>` +
    `<url><loc>${origin}/glossary</loc><changefreq>monthly</changefreq><priority>0.6</priority></url>` +
    `<url><loc>${origin}/cheapest-creatine</loc><changefreq>daily</changefreq><priority>0.8</priority></url>` +
    `<url><loc>${origin}/black-friday</loc><changefreq>daily</changefreq><priority>0.8</priority></url>` +
    // Calculators: each targets its own search ("creatine dosage
    // calculator"), plus the index page.
    `<url><loc>${origin}/calculators</loc><changefreq>weekly</changefreq><priority>0.6</priority></url>` +
    `<url><loc>${origin}/calculators/protein</loc><changefreq>weekly</changefreq><priority>0.7</priority></url>` +
    SUPPLEMENT_DOSAGES.map(
      (s) => `<url><loc>${origin}/calculators/${s.slug}</loc><changefreq>weekly</changefreq><priority>0.7</priority></url>`,
    ).join('') +
    BODY_CALCULATORS.map(
      (c) => `<url><loc>${origin}/calculators/${c.slug}</loc><changefreq>monthly</changefreq><priority>0.7</priority></url>`,
    ).join('') +
    // The "Which supplement?" quiz and its goal pages. The product lists on
    // the goal pages can change with every scan, hence weekly.
    `<url><loc>${origin}${FINDER_PATH}</loc><changefreq>monthly</changefreq><priority>0.7</priority></url>` +
    SUPPLEMENT_GOALS.map(
      (g) => `<url><loc>${origin}${FINDER_PATH}/${g.slug}</loc><changefreq>weekly</changefreq><priority>0.7</priority></url>`,
    ).join('');

  // Brand comparison pages: every brand pair, in alphabetical order (the
  // same canonical rule as brand-comparison-page.ts), one URL per pair.
  //
  // Only brands with enough products (core/brand-comparison-index.ts); the
  // page itself says noindex for every other pair, by the same function.
  const comparable = comparableBrandSlugs(brandCategoryPairs);
  const comparisonPairs: string[] = [];
  const sortedBrands = [...filters.brands]
    .map((b) => brandSlug(b))
    .filter((b) => comparable.has(b))
    .sort();
  for (let i = 0; i < sortedBrands.length; i++) {
    for (let j = i + 1; j < sortedBrands.length; j++) {
      comparisonPairs.push(`${sortedBrands[i]}-vs-${sortedBrands[j]}`);
    }
  }
  const comparisonUrls = comparisonPairs
    .map((pair) => `<url><loc>${origin}/compare/${pair}</loc><changefreq>weekly</changefreq><priority>0.6</priority></url>`)
    .join('');

  // Guides: informational content, as important as product and category
  // pages (0.7).
  const articleUrls =
    `<url><loc>${origin}/guides</loc><changefreq>weekly</changefreq><priority>0.6</priority></url>` +
    articles
      .map(
        (a) =>
          `<url><loc>${origin}/guides/${a.slug}</loc><lastmod>${new Date(a.publishedAt).toISOString()}</lastmod><changefreq>monthly</changefreq><priority>0.7</priority></url>`,
      )
      .join('');

  return {
    products: { urls: productUrls, lastmod: newest(movedProducts.map((p) => p.lastModifiedAt)) },
    'flat-products': { urls: flatProductUrls, lastmod: null },
    reviews: { urls: reviewUrls, lastmod: newest(products.filter((p) => p.hasReviewContent).map((p) => p.lastModifiedAt)) },
    brands: { urls: brandUrls, lastmod: null },
    'brand-categories': { urls: brandCategoryUrls, lastmod: null },
    categories: { urls: categoryUrls, lastmod: null },
    comparisons: { urls: comparisonUrls, lastmod: null },
    guides: { urls: articleUrls, lastmod: newest(articles.map((a) => a.publishedAt)) },
    pages: { urls: `<url><loc>${origin}/</loc><changefreq>hourly</changefreq><priority>1.0</priority></url>` + legalUrls, lastmod: null },
  };
}

const XML_HEAD = `<?xml version="1.0" encoding="UTF-8"?>`;
const SITEMAP_NS = `xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"`;

app.get(`${BASE_PATH}/sitemap.xml`, async (req, res) => {
  try {
    const parts = await sitemapParts(EDITION_ORIGIN);
    const entries = SITEMAP_PARTS.filter((name) => !UNLISTED_PARTS.includes(name) && parts[name].urls.length > 0)
      .map((name) => {
        const lastmod = parts[name].lastmod;
        const date = lastmod !== null ? `<lastmod>${new Date(lastmod).toISOString()}</lastmod>` : '';
        return `<sitemap><loc>${EDITION_ORIGIN}/sitemap-${name}.xml</loc>${date}</sitemap>`;
      })
      .join('');
    res.set('Content-Type', 'application/xml');
    res.send(`${XML_HEAD}<sitemapindex ${SITEMAP_NS}>${entries}</sitemapindex>`);
  } catch (error) {
    console.error('sitemap.xml could not be built:', error);
    res.status(502).send('The sitemap is unavailable right now.');
  }
});

for (const name of SITEMAP_PARTS) {
  app.get(`${BASE_PATH}/sitemap-${name}.xml`, async (req, res) => {
    try {
      const part = (await sitemapParts(EDITION_ORIGIN))[name];
      res.set('Content-Type', 'application/xml');
      res.send(`${XML_HEAD}<urlset ${SITEMAP_NS}>${part.urls}</urlset>`);
    } catch (error) {
      console.error(`sitemap-${name}.xml could not be built:`, error);
      res.status(502).send('The sitemap is unavailable right now.');
    }
  });
}

// The store link is relative (/go/:id), so visitors click an address on the
// domain they see rather than an unfamiliar API host (careful users read
// that as a phishing link). This proxies the backend's real /go/{id} on the
// server and passes the same 302 through; the backend click counter keeps
// working. Search engine bots are recognized by user agent: not exact, but
// the goal is keeping the click counter close to real people, not security.
const BOT_USER_AGENT = /bot|crawler|spider|crawling|bingpreview|slurp|duckduck|yandex|baidu|facebookexternalhit|embedly|quora|pinterest|whatsapp|telegram/i;

app.get(`${BASE_PATH}/go/:id`, async (req, res) => {
  // /go/{id} is not a content page but an endpoint that 302s away. A robots
  // Disallow doesn't keep an address OUT of the index, it only stops the
  // content being read: a search engine that learns the address elsewhere
  // indexes it with "no description available" (this happened on the
  // Turkish site, where the redirect outranked the home page for a brand
  // search). The right signal is this header: the bot can fetch the page,
  // sees "noindex" and drops the address. That's why robots.txt has no
  // Disallow for it; otherwise the bot would never see this header.
  res.set('X-Robots-Tag', 'noindex, nofollow');

  const isBot = BOT_USER_AGENT.test(req.get('user-agent') ?? '');

  try {
    const response = await apiFetch(`/go/${req.params.id}`, {
      redirect: 'manual',
      // No click count for bots: the counter feeds the click report shared
      // with brands, and bot traffic would make it misleading.
      headers: isBot ? { 'X-Bot-Request': '1' } : undefined,
    });
    const location = response.headers.get('location');
    res.redirect(302, location ?? `${BASE_PATH}/`);
  } catch (error) {
    console.error('/go/:id redirect failed:', error);
    res.redirect(302, `${BASE_PATH}/`);
  }
});

// Only the US instance answers /robots.txt: crawlers read it at the host root,
// and Caddy sends nothing outside /uk to the UK instance.
app.get('/robots.txt', (req, res) => {
  res.set('Content-Type', 'text/plain');
  // A request from any host other than the canonical one gets a different
  // robots.txt: that copy isn't open to crawling at all and announces no
  // sitemap. Together with the X-Robots-Tag header above that's two
  // independent signals (one stops crawling, one stops indexing).
  if ((req.hostname || '').toLowerCase() !== CANONICAL_HOST) {
    res.send('User-agent: *\nDisallow: /\n');
    return;
  }
  // DELIBERATELY no Disallow for /go/{id}; see the note on that route.
  //
  // /cdn-cgi/ is Cloudflare's own injected path: its email obfuscation turns
  // mailto: links into /cdn-cgi/l/email-protection, which a bot following
  // without JavaScript gets a 404 from. Here Disallow IS the right tool:
  // the goal is that bots never request the path, and it isn't our content.
  // Every open edition's sitemap: the UK section's lives at /uk/sitemap.xml,
  // and crawlers read robots.txt only at the host root, which is this instance.
  const sitemaps = [
    `${CANONICAL_ORIGIN}/sitemap.xml`,
    ...listedEditions()
      .filter((edition) => edition.basePath !== '')
      .map((edition) => `${CANONICAL_ORIGIN}${edition.basePath}/sitemap.xml`),
  ];
  res.send(
    `User-agent: *\nAllow: /\nDisallow: /cdn-cgi/\n\n${sitemaps.map((url) => `Sitemap: ${url}`).join('\n')}\n`,
  );
});

/**
 * Serve static files from /browser
 */
app.use(
  BASE_PATH || '/',
  express.static(browserDistFolder, {
    maxAge: '1y',
    index: false,
    redirect: false,
  }),
);

/**
 * A short-lived in-memory cache for server-rendered pages.
 *
 * Most of the home page's time to first byte is Angular's rendering (product
 * cards, charts, FAQs), not waiting on the backend. The TTL matches the
 * backend's output cache so the two layers don't serve data of different
 * freshness.
 *
 * Deliberate limits:
 * - Only GET, and only HTML that returned 200. Redirects (old product URLs,
 *   canonical slugs) and error responses are never cached; serving a
 *   temporary 503 to everyone for a minute would mislead search engines.
 * - Nothing personal: the watchlist page and requests carrying a recovery
 *   link stay out.
 * - A response that sets a cookie is not cached.
 */
const SSR_CACHE_TTL_MS = 60_000;
// Pages are ~0.5 MB, so the cap is deliberately low: roughly a 70 MB upper
// bound. With a 60-second TTL a bigger cap wouldn't raise the hit rate; its
// real job is stopping a crawler that walks thousands of URLs from filling
// memory.
const SSR_CACHE_MAX_ENTRIES = 120;
/** One huge page mustn't fill the cache; anything above this isn't stored. */
const SSR_CACHE_MAX_BYTES = 1_000_000;

interface SsrCacheEntry {
  expiresAt: number;
  status: number;
  headers: [string, string][];
  body: string;
}

/** Insertion order is kept, so the oldest entry is always the first key. */
const ssrCache = new Map<string, SsrCacheEntry>();

// Requests with an unknown query parameter stay out too (26 Sept); the
// reasoning, and why they aren't dropped from the key, is in ssr-cache-key.ts.
function requestCacheKey(req: express.Request): string | null {
  return ssrCacheKey(req.method, req.originalUrl, BASE_PATH);
}

app.use((req, res, next) => {
  const key = requestCacheKey(req);

  if (key) {
    const hit = ssrCache.get(key);
    if (hit && hit.expiresAt > Date.now()) {
      // Move the most recently used entry to the end so eviction order stays right.
      ssrCache.delete(key);
      ssrCache.set(key, hit);
      for (const [name, value] of hit.headers) res.setHeader(name, value);
      res.setHeader('X-SSR-Cache', 'HIT');
      res.status(hit.status).send(hit.body);
      return;
    }
    if (hit) ssrCache.delete(key);
  }

  // Angular ignores proxy headers (Forwarded, X-Forwarded-*) unless
  // trustProxyHeaders is set, but it logged a warning on every request
  // (3×506 lines in 2 hours live, Oct 12). Express is done with them above;
  // removing them here leaves the render unchanged and only stops the
  // warning. Trust is deliberately not widened: the canonical origin comes
  // from the environment, not from the request.
  for (const name of Object.keys(req.headers)) {
    if (name === 'forwarded' || name.startsWith('x-forwarded-')) delete req.headers[name];
  }

  angularApp
    .handle(req)
    .then(async (response) => {
      if (!response) return next();

      // Angular turns router.navigate() calls during rendering into 302
      // (temporary) redirects. Our canonical redirects are PERMANENT: a
      // product's right address is always the slugged one. A 302 tells
      // Google "keep the old address, keep checking", so those pages pile up
      // under "Page with redirect" and validation keeps failing.
      //
      // Only redirects to a product or review address become 301s (review
      // since 2026-10-06: a slugless or wrong-slug review URL now goes to the
      // canonical one). Ones that land on the home page are OUT of scope:
      // they mean "no such product", not a permanent move; a 301 would tell
      // Google "this product is now the home page".
      const location = response.headers.get('location');
      const target = location ? new URL(location, 'https://x').pathname : '';
      if (
        response.status === 302 &&
        (target.startsWith(`${BASE_PATH}/product/`) || target.startsWith(`${BASE_PATH}/review/`))
      ) {
        response = new Response(response.body, {
          status: 301,
          statusText: 'Moved Permanently',
          headers: response.headers,
        });
      }

      const contentType = response.headers.get('content-type') ?? '';
      const setsCookie = response.headers.has('set-cookie');
      const cacheable =
        key !== null && response.status === 200 && contentType.includes('text/html') && !setsCookie;

      if (!cacheable) {
        return writeResponseToNodeResponse(response, res);
      }

      // We read the body ourselves, so we also write the response by hand;
      // writeResponseToNodeResponse consumes the stream and leaves nothing.
      const body = await response.text();
      const headers: [string, string][] = [];
      response.headers.forEach((value, name) => {
        // Length and encoding headers go stale the moment we write the body
        // ourselves; copying them led to a Content-Length that didn't match
        // the body. Express computes the right one.
        const lower = name.toLowerCase();
        if (lower === 'content-length' || lower === 'content-encoding' || lower === 'transfer-encoding') {
          return;
        }
        headers.push([name, value]);
      });

      if (Buffer.byteLength(body) <= SSR_CACHE_MAX_BYTES) {
        if (ssrCache.size >= SSR_CACHE_MAX_ENTRIES) {
          const oldest = ssrCache.keys().next().value;
          if (oldest !== undefined) ssrCache.delete(oldest);
        }
        ssrCache.set(key, {
          expiresAt: Date.now() + SSR_CACHE_TTL_MS,
          status: response.status,
          headers,
          body,
        });
      }

      for (const [name, value] of headers) res.setHeader(name, value);
      res.setHeader('X-SSR-Cache', 'MISS');
      res.status(response.status).send(body);
      return;
    })
    .catch(next);
});

/**
 * Start the server if this module is the main entry point, or it is ran via PM2.
 * The server listens on the port defined by the `PORT` environment variable, or defaults to 4000.
 */
if (isMainModule(import.meta.url) || process.env['pm_id']) {
  const port = process.env['PORT'] || 4000;
  app.listen(port, (error) => {
    if (error) {
      throw error;
    }

    console.log(`Node Express server listening on http://localhost:${port}`);
  });
}

/**
 * Request handler used by the Angular CLI (for dev-server and during build) or Firebase Cloud Functions.
 */
export const reqHandler = createNodeRequestHandler(app);
