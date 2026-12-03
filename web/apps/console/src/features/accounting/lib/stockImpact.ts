export function conflictsWithShopReservation(line: { after: number; reservedQuantity?: number | null }) {
  const reserved = line.reservedQuantity ?? 0
  return reserved > 0 && line.after < reserved
}
