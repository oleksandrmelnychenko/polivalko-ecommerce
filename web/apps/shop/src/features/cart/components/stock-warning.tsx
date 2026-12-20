export function StockWarning({ message }: { message?: string | null }) {
  return message ? <p className="stock-warning" role="status">{message}</p> : null;
}
