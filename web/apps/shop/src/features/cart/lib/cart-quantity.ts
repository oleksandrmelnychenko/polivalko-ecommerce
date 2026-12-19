type QuantityLine = { quantity: number; byMetre?: boolean };

export function cartQuantityLabel(lines: readonly QuantityLine[]): string {
  let metres = 0;
  let pieces = 0;
  for (const line of lines) {
    if (line.byMetre) metres += line.quantity;
    else pieces += line.quantity;
  }
  return [metres && `${metres} м`, pieces && `${pieces} шт.`].filter(Boolean).join(" · ");
}
