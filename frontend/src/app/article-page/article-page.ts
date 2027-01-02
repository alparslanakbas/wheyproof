import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';

import { formatArticleDate } from '../core/article-date';
import { Article } from '../core/article.model';
import { ArticlesService } from '../core/articles.service';
import { buildBreadcrumbJsonLd } from '../core/breadcrumb';
import { canonicalOrigin } from '../core/canonical-link';
import { isHealthPageIndexed } from '../core/health-pages';
import { showNotFound } from '../core/not-found-navigation';
import { PageMetaService, upsertJsonLdScript } from '../core/page-meta.service';
import { FOUNDER, SITE_NAME } from '../core/site-identity';
import { withSitePaths } from '../core/site-path';
import { SiteHeader } from '../site-header/site-header';

@Component({
  selector: 'app-article-page',
  imports: [RouterLink, SiteHeader],
  templateUrl: './article-page.html',
})
export class ArticlePage implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly articlesService = inject(ArticlesService);
  private readonly pageMeta = inject(PageMetaService);
  private readonly document = inject(DOCUMENT);
  private structuredDataEl: HTMLScriptElement | null = null;
  private breadcrumbEl: HTMLScriptElement | null = null;

  protected readonly article = signal<Article | null>(null);
  protected readonly loading = signal(true);
  protected readonly formatArticleDate = formatArticleDate;

  ngOnInit(): void {
    this.route.paramMap.subscribe((params) => {
      const slug = params.get('slug') ?? '';
      this.loadArticle(slug);
    });
  }

  private loadArticle(slug: string): void {
    this.loading.set(true);

    this.articlesService.getArticleBySlug(slug).subscribe({
      next: (article) => {
        this.article.set({ ...article, body: withSitePaths(article.body) });
        this.setMeta(article);
        this.loading.set(false);
      },
      // A missing guide is a real 404 (redirecting it to the list would be a
      // soft 404). A temporary error falls back to the list instead of
      // claiming the page is gone.
      error: (err: HttpErrorResponse) => {
        if (err.status === 404) {
          showNotFound(this.router);
          return;
        }
        void this.router.navigate(['/guides']);
      },
    });
  }

  private setMeta(article: Article): void {
    const title = `${article.title} | ${SITE_NAME}`;

    this.pageMeta.set({
      title,
      description: article.summary,
      canonicalPath: `/guides/${article.slug}`,
      noIndex: !isHealthPageIndexed(`/guides/${article.slug}`),
      ogType: 'article',
      ogImage: article.coverImageUrl ?? undefined,
    });

    // A real Person as author (an E-E-A-T signal); see core/site-identity.ts.
    const jsonLd = {
      '@context': 'https://schema.org',
      '@type': 'Article',
      headline: article.title,
      description: article.summary,
      datePublished: article.publishedAt,
      // Only when the text really changed after publishing; no date is made up.
      ...(article.updatedAt ? { dateModified: article.updatedAt } : {}),
      ...(article.coverImageUrl ? { image: article.coverImageUrl } : {}),
      author: { '@type': 'Person', name: FOUNDER.name, url: FOUNDER.blogUrl },
      // Logo: the same 512 px icon as the Organization schema (Google lists it as recommended; SEO
      // audit, item 9).
      publisher: {
        '@type': 'Organization',
        name: SITE_NAME,
        logo: { '@type': 'ImageObject', url: `${canonicalOrigin(this.document)}/icons/icon-512x512.png` },
      },
      mainEntityOfPage: `${canonicalOrigin(this.document)}/guides/${article.slug}`,
    };

    this.structuredDataEl = upsertJsonLdScript(this.document, this.structuredDataEl, jsonLd);

    this.breadcrumbEl = upsertJsonLdScript(
      this.document,
      this.breadcrumbEl,
      buildBreadcrumbJsonLd(this.document, [
        { name: 'Home', path: '/' },
        { name: 'Guides', path: '/guides' },
        { name: article.title, path: `/guides/${article.slug}` },
      ]),
    );
  }
}
