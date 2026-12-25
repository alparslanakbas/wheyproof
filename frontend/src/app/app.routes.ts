import { Routes, UrlSegment } from '@angular/router';

import { DealsList } from './deals-list/deals-list';
import { BODY_CALCULATORS } from './core/body-calculators';
import { PRODUCT_PAIR_PAGES } from './core/comparison.service';

// The home page (DealsList) stays eager on purpose: it is the first SSR
// request and the most visited route, and lazy loading would add a round
// trip to the first load. Every other page is lazy; PreloadAllModules (see
// app.config.ts) fetches them in the background once the home page is idle,
// so a click does not wait on the network.
export const routes: Routes = [
  { path: '', component: DealsList },
  { path: 'product/:id', component: DealsList },
  { path: 'product/:id/:slug', component: DealsList },
  {
    path: 'brand/:brandSlug',
    loadComponent: () => import('./brand-page/brand-page').then((m) => m.BrandPage),
  },
  // Brand x category pages, for searches such as "transparent labs protein
  // powder".
  {
    path: 'brand/:brandSlug/:categorySlug',
    loadComponent: () => import('./brand-page/brand-page').then((m) => m.BrandPage),
  },
  {
    path: 'categories',
    loadComponent: () => import('./category-list-page/category-list-page').then((m) => m.CategoryListPage),
  },
  {
    path: 'brands',
    loadComponent: () => import('./brand-list-page/brand-list-page').then((m) => m.BrandListPage),
  },
  {
    path: 'category/:categorySlug',
    loadComponent: () => import('./category-page/category-page').then((m) => m.CategoryPage),
  },
  {
    path: 'privacy',
    loadComponent: () => import('./privacy-policy-page/privacy-policy-page').then((m) => m.PrivacyPolicyPage),
  },
  {
    path: 'cookies',
    loadComponent: () => import('./cookie-policy-page/cookie-policy-page').then((m) => m.CookiePolicyPage),
  },
  {
    path: 'terms',
    loadComponent: () => import('./terms-page/terms-page').then((m) => m.TermsPage),
  },
  {
    path: 'guides',
    loadComponent: () => import('./article-list-page/article-list-page').then((m) => m.ArticleListPage),
  },
  {
    path: 'guides/:slug',
    loadComponent: () => import('./article-page/article-page').then((m) => m.ArticlePage),
  },
  {
    path: 'how-it-works',
    loadComponent: () => import('./how-it-works-page/how-it-works-page').then((m) => m.HowItWorksPage),
  },
  {
    path: 'about',
    loadComponent: () => import('./about-page/about-page').then((m) => m.AboutPage),
  },
  {
    path: 'contact',
    loadComponent: () => import('./contact-page/contact-page').then((m) => m.ContactPage),
  },
  {
    path: 'bot',
    loadComponent: () => import('./bot-page/bot-page').then((m) => m.BotPage),
  },
  {
    path: 'glossary',
    loadComponent: () => import('./glossary-page/glossary-page').then((m) => m.GlossaryPage),
  },
  {
    path: 'review/:id/:slug',
    loadComponent: () => import('./product-review-page/product-review-page').then((m) => m.ProductReviewPage),
  },
  // Without a slug this answered 404 (the product page answers 301); the component redirects to the canonical URL.
  {
    path: 'review/:id',
    loadComponent: () => import('./product-review-page/product-review-page').then((m) => m.ProductReviewPage),
  },
  {
    path: 'calculators',
    loadComponent: () => import('./calculator-list-page/calculator-list-page').then((m) => m.CalculatorListPage),
  },
  // ORDER MATTERS: the specific calculator routes come before the generic
  // 'calculators/:slug' below.
  {
    path: 'calculators/protein',
    loadComponent: () => import('./protein-calculator-page/protein-calculator-page').then((m) => m.ProteinCalculatorPage),
  },
  // Body calculators (calories/TDEE, BMI, water) are generated from config,
  // so adding a tool does not touch this file. The slug reaches the component
  // as a ROUTE PARAMETER (':slug'); passing it through `data` on a fixed path
  // was tried and never arrived.
  ...BODY_CALCULATORS.map((calc) => ({
    matcher: (segments: UrlSegment[]) =>
      segments.length === 2 && segments[0].path === 'calculators' && segments[1].path === calc.slug
        ? { consumed: segments, posParams: { slug: segments[1] } }
        : null,
    loadComponent: () => import('./body-calculator-page/body-calculator-page').then((m) => m.BodyCalculatorPage),
  })),
  // Supplement dose and cost calculators (creatine, beta-alanine, citrulline,
  // EAA) share one component, configured per slug. Generic, so LAST: an
  // unknown slug is caught here and sent back to /calculators.
  {
    path: 'calculators/:slug',
    loadComponent: () => import('./supplement-dosage-page/supplement-dosage-page').then((m) => m.SupplementDosagePage),
  },
  // Season page, permanent address with no year (see black-friday-page.ts).
  {
    path: 'black-friday',
    loadComponent: () => import('./black-friday-page/black-friday-page').then((m) => m.BlackFridayPage),
  },
  {
    path: 'price-index',
    loadComponent: () => import('./price-index-page/price-index-page').then((m) => m.PriceIndexPage),
  },
  {
    // Permanent list: the cheapest creatine by price per pound (US) / kilogram (UK).
    path: 'cheapest-creatine',
    loadComponent: () => import('./cheapest-creatine-page/cheapest-creatine-page').then((m) => m.CheapestCreatinePage),
  },
  // The "Which supplement should I take?" quiz and one result page per goal.
  // The goal page is a single parameterized route so the goal list (with all
  // its page copy) stays out of the main bundle; an unknown goal shows a 404.
  {
    path: 'which-supplement',
    loadComponent: () => import('./supplement-finder-page/supplement-finder-page').then((m) => m.SupplementFinderPage),
  },
  {
    path: 'which-supplement/:slug',
    loadComponent: () => import('./supplement-goal-page/supplement-goal-page').then((m) => m.SupplementGoalPage),
  },
  {
    path: 'watchlist',
    loadComponent: () => import('./favorites-page/favorites-page').then((m) => m.FavoritesPage),
  },
  {
    path: 'compare/:pair',
    loadComponent: () => import('./brand-comparison-page/brand-comparison-page').then((m) => m.BrandComparisonPage),
  },
  // Product comparison: one tool page for every pair, which it reads from the
  // fragment (see PRODUCT_PAIR_PAGES).
  {
    path: 'compare-products',
    loadComponent: () => import('./product-comparison-page/product-comparison-page').then((m) => m.ProductComparisonPage),
  },
  ...(PRODUCT_PAIR_PAGES
    ? [
        {
          path: 'compare-products/:pair',
          loadComponent: () =>
            import('./product-comparison-page/product-comparison-page').then((m) => m.ProductComparisonPage),
        },
      ]
    : []),
  // Admin panel. Linked from nowhere, absent from the sitemap and noindex.
  // The real protection is Cloudflare Access in front of it and the session
  // cookie behind it; these only keep it out of search results.
  {
    path: 'admin',
    loadComponent: () => import('./admin-page/admin-page').then((m) => m.AdminPage),
  },
  // Pages whose content is missing arrive here with `skipLocationChange`
  // (see core/not-found-navigation.ts): the address bar keeps the requested
  // URL, only the rendered component changes.
  {
    path: 'not-found',
    loadComponent: () => import('./not-found-page/not-found-page').then((m) => m.NotFoundPage),
  },
  // MUST STAY LAST: the catch-all lets no later route match. Without it an
  // unmatched URL fell through to Express's bare "Cannot GET /..." page.
  {
    path: '**',
    loadComponent: () => import('./not-found-page/not-found-page').then((m) => m.NotFoundPage),
  },
];
