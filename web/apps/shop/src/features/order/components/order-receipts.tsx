import type { Receipt } from "@polivalko/shared/api/types";
import { formatMoney } from "@polivalko/shared/lib/format";
import { receiptKindLabel } from "@polivalko/shared/lib/labels";
import { safeHttpUrl } from "@polivalko/shared/lib/safe-url";

export function OrderReceipts({ receipts }: { receipts: Receipt[] }) {
  return (
    <section className="order-card" aria-labelledby="receipts-title">
      <h2 id="receipts-title">Чеки</h2>
      <ul className="receipts">
        {receipts.map((r) => {
          const safeUrl = safeHttpUrl(r.url);
          return (
            <li key={r.id}>
              <span>
                {receiptKindLabel[r.kind] ?? r.kind}, <span className="money">{formatMoney(r.amount)}</span>
                <br />
                <span className="muted">
                  Фіскальний номер <span className="code">{r.fiscalCode}</span>
                </span>
              </span>
              {safeUrl && (
                <a className="link" href={safeUrl} target="_blank" rel="noopener noreferrer">
                  Відкрити чек
                </a>
              )}
            </li>
          );
        })}
      </ul>
    </section>
  );
}
