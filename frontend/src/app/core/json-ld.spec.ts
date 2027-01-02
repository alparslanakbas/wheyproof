import { upsertJsonLdScript } from './page-meta.service';

describe('upsertJsonLdScript', () => {
  // Every test has its own document. Test files that run in the same worker share one `document`, and a block left
  // behind by another file broke the counts below (2027-01-02: it stopped an unrelated release on the sister site).
  let doc: Document;
  beforeEach(() => (doc = document.implementation.createHTMLDocument('')));

  // A scraped product name containing "</script>" closed the tag in SSR output
  // and ran the rest on the page, with the admin's session since the panel
  // shares the origin (security review, 2026-09-25).
  it('keeps a </script> in a product name from closing the tag', () => {
    const name = 'X </script><script>alert(1)</script>';

    const el = upsertJsonLdScript(doc, null, { name });

    expect(doc.head.innerHTML).not.toContain('</script><script>');
    expect(el.textContent).not.toContain('<');
    expect(JSON.parse(el.textContent!).name).toBe(name);
  });

  // Hydration (2026-10-07): the component is rebuilt in the browser without a reference and a second block was
  // appended next to the server-rendered one (every block twice on the live site). First call = server, second = client.
  describe('same-type block', () => {
    const blocks = () => [...doc.head.querySelectorAll('script[type="application/ld+json"]')];

    it('is updated in place instead of appended again, even without a reference', () => {
      const server = upsertJsonLdScript(doc, null, { '@type': 'BreadcrumbList', name: 'old' });
      const client = upsertJsonLdScript(doc, null, { '@type': 'BreadcrumbList', name: 'new' });

      expect(client).toBe(server);
      expect(blocks()).toHaveLength(1);
      expect(JSON.parse(client.textContent!).name).toBe('new');
    });

    // A product page's block is a Product, or a ProductGroup when it is sold in several sizes. Left under the old
    // type, the next page's Product would have been added beside it.
    it('carries its new type after an update that changes it', () => {
      const el = upsertJsonLdScript(doc, null, { '@type': 'Product' });

      upsertJsonLdScript(doc, el, { '@type': 'ProductGroup' });

      expect(el.getAttribute('data-ld')).toBe('ProductGroup');
      expect(blocks()).toHaveLength(1);
    });

    it('keeps different types as separate blocks', () => {
      upsertJsonLdScript(doc, null, { '@type': 'BreadcrumbList' });
      upsertJsonLdScript(doc, null, { '@type': 'FAQPage' });

      expect(blocks().map((b) => b.getAttribute('data-ld'))).toEqual(['BreadcrumbList', 'FAQPage']);
    });

    it('still creates a new block per call for data without a type', () => {
      upsertJsonLdScript(doc, null, [{ '@type': 'Product' }]);
      upsertJsonLdScript(doc, null, [{ '@type': 'Product' }]);

      expect(blocks()).toHaveLength(2);
    });

    it('replaces a removed block with a new one', () => {
      upsertJsonLdScript(doc, null, { '@type': 'Product' }).remove();

      const fresh = upsertJsonLdScript(doc, null, { '@type': 'Product' });

      expect(fresh.isConnected).toBe(true);
      expect(blocks()).toHaveLength(1);
    });
  });
});
