/** The movement a payout made on the bank account: credited, debited, or none at all. */
export function formatPayoutNet(value: number | string, formatAmount: (fixed: string) => string): string {
  const numeric = Number(value)
  if (!Number.isFinite(numeric) || numeric === 0) return 'Без руху коштів'
  return (numeric < 0 ? 'Списано ' : 'Зараховано ') + formatAmount(Math.abs(numeric).toFixed(2))
}
