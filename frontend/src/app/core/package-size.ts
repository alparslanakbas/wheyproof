// Grams per unit, the exact international avoirdupois definitions. Must match
// the backend's ProductAttributeParser.ToGrams: US tubs are sold in pounds,
// and a different factor here would skew every per-serving price silently.
const GRAMS_PER_UNIT: Record<string, number> = {
  g: 1,
  kg: 1000,
  lb: 453.59237,
  oz: 28.349523125,
};

// "5 lb", or a box as "12 x 60 g".
const SIZE = /^(?:(\d+) x )?(\d+(?:\.\d+)?)\s*([a-z]+)$/i;

/**
 * Grams in a package size as the API writes it ("5 lb", "250 g", "1.5 kg"),
 * for a box ("12 x 60 g") with all its pieces. Null for counts ("30 servings",
 * "120 capsules") and drinks, where a weight would be invented.
 */
export function packageGrams(size: string | null | undefined): number | null {
  const match = SIZE.exec(size?.trim() ?? '');
  if (!match) return null;

  const gramsPerUnit = GRAMS_PER_UNIT[match[3].toLowerCase()];
  const value = Number(match[2]) * Number(match[1] ?? 1);
  return gramsPerUnit && value > 0 ? value * gramsPerUnit : null;
}

/** A size that already says how many pieces are in the box: "12 x 60 g". */
export function isBox(size: string | null | undefined): boolean {
  return /^\d+ x /.test(size?.trim() ?? '');
}
