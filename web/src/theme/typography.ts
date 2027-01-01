export const MIN_FONT_SIZE = 12
export const DEFAULT_FONT_SIZE = 14
export const MAX_FONT_SIZE = 20

export function normalizeFontSize(value: unknown): number {
  return typeof value === 'number' && Number.isInteger(value) && value >= MIN_FONT_SIZE && value <= MAX_FONT_SIZE
    ? value
    : DEFAULT_FONT_SIZE
}
