import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { CUSTOM_ELEMENTS_SCHEMA } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { SiteHeader } from '../site-header/site-header';
import { ArticlePage } from './article-page';

// Visitors and search engines have to read the same dates.
describe('ArticlePage: dates', () => {
  const jsonLd = () => document.head.querySelector('script[data-ld="Article"]');

  function open(updatedAt: string | null) {
    TestBed.configureTestingModule({
      imports: [ArticlePage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: ActivatedRoute, useValue: { paramMap: of(convertToParamMap({ slug: 'sales' })) } },
      ],
    });
    TestBed.overrideComponent(ArticlePage, {
      remove: { imports: [SiteHeader] },
      add: { schemas: [CUSTOM_ELEMENTS_SCHEMA] },
    });
    const fixture = TestBed.createComponent(ArticlePage);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController)
      .expectOne((r) => r.url.endsWith('/api/articles/sales'))
      .flush({
        id: 1,
        title: 'Sales',
        slug: 'sales',
        summary: 'Summary',
        body: '<p>Body</p>',
        coverImageUrl: null,
        publishedAt: '2026-10-20T15:00:00Z',
        updatedAt,
      });
    fixture.detectChanges();
    return {
      text: (fixture.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' '),
      data: JSON.parse(jsonLd()!.textContent!) as Record<string, unknown>,
    };
  }

  // The document is shared with other test files.
  afterEach(() => document.head.querySelectorAll('script[type="application/ld+json"]').forEach((el) => el.remove()));

  it('shows and reports when the text was changed', () => {
    const { text, data } = open('2027-01-02T01:01:36Z');

    expect(text).toContain('Published October 20, 2026, updated January 1, 2027');
    expect(data['dateModified']).toBe('2027-01-02T01:01:36Z');
    expect(data['datePublished']).toBe('2026-10-20T15:00:00Z');
  });

  it('claims no update for a text that never changed', () => {
    const { text, data } = open(null);

    expect(text).toContain('October 20, 2026');
    expect(text).not.toContain('updated');
    expect(data).not.toHaveProperty('dateModified');
  });
});
