import { buildBrandFaqs } from './brand-faqs';

const input = { brandName: 'Huel', couponCodes: [], totalProducts: 12, averageDiscountPercent: null, topCategoryLabel: null };

describe('buildBrandFaqs', () => {
  it('a brand without a code gets one honest answer about codes, not a set of coupon questions', () => {
    const faqs = buildBrandFaqs(input);

    expect(faqs.filter((f) => /coupon/i.test(f.question)).map((f) => f.question)).toEqual(['Is there a Huel coupon code?']);
    expect(faqs[0].answer).toMatch(/^We have none we could verify right now/);
  });

  it('a brand with a code names it and keeps the questions about codes', () => {
    const faqs = buildBrandFaqs({ ...input, couponCodes: ['SAVE10'] });

    expect(faqs[0].answer).toContain('SAVE10');
    expect(faqs.filter((f) => /coupon/i.test(f.question))).toHaveLength(3);
  });
});
