import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { ThemeService } from '../core/theme.service';
import { DealsList } from './deals-list';

// The home page opens on the store sales tab, and its search box only looked there: a product that wasn't on sale
// that day came back as "no products" (7 of the 13 empty searches in the access log, 29 Sept - 23 Dec).
describe('DealsList - search box', () => {
  let page: any;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      imports: [DealsList],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        // The real one calls window.matchMedia when created, which jsdom lacks.
        { provide: ThemeService, useValue: { preference: signal('system') } },
      ],
    });
    const fixture = TestBed.createComponent(DealsList);
    fixture.detectChanges(); // the page opens: the state in the address is read before any typing
    page = fixture.componentInstance;
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => vi.useRealTimers());

  // The typing delay and the address update finish after every step.
  const act = async (step: () => void) => {
    step();
    await vi.advanceTimersByTimeAsync(1000);
  };
  const search = (text: string) => act(() => page.onSearchChange(text));
  const lastRequest = () => {
    const request = http.match((r) => /\/api\/(products|deals|store-deals)$/.test(r.url)).at(-1)!.request;
    return { list: request.url.split('/').at(-1), search: request.params.get('search'), brands: request.params.getAll('brands') };
  };

  it('looks at every product when the search starts on the default tab', async () => {
    await search('isolate');

    expect(lastRequest()).toEqual({ list: 'products', search: 'isolate', brands: null });
  });

  it('keeps a tab picked after the search while typing goes on', async () => {
    await search('whey');
    await act(() => page.setViewMode('store'));
    await search('whey isolate');

    expect(lastRequest().list).toBe('store-deals');
  });

  it('stays on "Real price drops" for a visitor who picked it', async () => {
    await act(() => page.setViewMode('deals'));
    await search('whey');

    expect(lastRequest().list).toBe('deals');
  });

  it('"Search all products" drops the filters and keeps the text', async () => {
    await act(() => page.setViewMode('deals'));
    await act(() => page.toggleBrand('Nutrex'));
    await search('isolate');
    expect(lastRequest().brands).toEqual(['Nutrex']);

    await act(() => page.clearFilters(true));

    expect(lastRequest()).toEqual({ list: 'products', search: 'isolate', brands: null });
  });
});
