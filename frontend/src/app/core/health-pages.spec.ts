import { isHealthPageIndexed } from './health-pages';

describe('isHealthPageIndexed', () => {
  it('keeps a health page without sources out of the index', () => {
    for (const path of ['/guides/creatine-what-to-know', '/calculators/creatine-dosage', '/which-supplement', '/glossary'])
      expect(isHealthPageIndexed(path)).toBe(false);
  });

  it('lists the report made from our own prices', () => {
    expect(isHealthPageIndexed('/guides/are-supplement-sales-real')).toBe(true);
  });
});
