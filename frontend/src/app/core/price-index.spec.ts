import { ALL_CATEGORIES, categoryName, monthName, previousMonthName, signed } from './price-index';

describe('price index texts', () => {
  it('names a month, whatever the time zone of the machine', () => {
    expect(monthName('2026-10-01')).toBe('October 2026');
    expect(monthName('2027-01-01')).toBe('January 2027');
  });

  it('names the month before, across the turn of the year', () => {
    expect(previousMonthName('2026-10-01')).toBe('September');
    expect(previousMonthName('2027-01-01')).toBe('December');
  });

  it('writes a change with its sign', () => {
    expect(signed(1.41)).toBe('+1.41%');
    expect(signed(-0.01)).toBe('−0.01%');
    expect(signed(0)).toBe('0.00%');
    expect(signed(-20.04, 1)).toBe('−20.0%');
    expect(signed(0.29, 2, '')).toBe('+0.29');
  });

  it('names a category and the row over all of them', () => {
    expect(categoryName('protein-powder')).toBe('Protein Powder');
    expect(categoryName(ALL_CATEGORIES)).toBe('All categories');
  });
});
