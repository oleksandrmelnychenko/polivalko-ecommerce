"use client";

import { useState } from "react";
import { formatMoney } from "@polivalko/shared/lib/format";
import type { Money } from "@polivalko/shared/api/types";

export type BankTransferDetails = {
  recipientName: string;
  taxId?: string | null;
  iban: string;
  bankName?: string | null;
  purpose: string;
};

export function OrderBankTransfer({ details, total }: { details: BankTransferDetails; total: Money }) {
  const [copied, setCopied] = useState<string | null>(null);

  async function copy(key: string, value: string) {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(key);
      window.setTimeout(() => setCopied((cur) => (cur === key ? null : cur)), 2000);
    } catch {
      // Clipboard API unavailable
    }
  }

  return (
    <section className="order-card" aria-labelledby="order-iban-title">
      <h2 id="order-iban-title">Оплата за реквізитами (IBAN)</h2>
      <p className="muted" style={{ marginBottom: 12 }}>
        Перекажіть <strong>{formatMoney(total)}</strong> за реквізитами нижче. Після надходження коштів менеджер підтвердить оплату й відправить замовлення.
      </p>
      <dl className="order-iban-list" style={{ display: "grid", gap: 8, margin: 0 }}>
        <div>
          <dt className="muted" style={{ fontSize: 13 }}>Отримувач</dt>
          <dd style={{ margin: 0, fontWeight: 600 }}>{details.recipientName}</dd>
        </div>
        {details.taxId && (
          <div>
            <dt className="muted" style={{ fontSize: 13 }}>Код ЄДРПОУ / РНОКПП</dt>
            <dd style={{ margin: 0, display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap" }}>
              <code>{details.taxId}</code>
              <button type="button" className="btn btn--ghost btn--sm" onClick={() => void copy("taxId", details.taxId!)}>
                {copied === "taxId" ? "Скопійовано" : "Копіювати"}
              </button>
            </dd>
          </div>
        )}
        <div>
          <dt className="muted" style={{ fontSize: 13 }}>Рахунок IBAN</dt>
          <dd style={{ margin: 0, display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap" }}>
            <code style={{ wordBreak: "break-all" }}>{details.iban}</code>
            <button type="button" className="btn btn--ghost btn--sm" onClick={() => void copy("iban", details.iban)}>
              {copied === "iban" ? "Скопійовано" : "Копіювати"}
            </button>
          </dd>
        </div>
        {details.bankName && (
          <div>
            <dt className="muted" style={{ fontSize: 13 }}>Банк</dt>
            <dd style={{ margin: 0 }}>{details.bankName}</dd>
          </div>
        )}
        <div>
          <dt className="muted" style={{ fontSize: 13 }}>Призначення платежу</dt>
          <dd style={{ margin: 0, display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap" }}>
            <span>{details.purpose}</span>
            <button type="button" className="btn btn--ghost btn--sm" onClick={() => void copy("purpose", details.purpose)}>
              {copied === "purpose" ? "Скопійовано" : "Копіювати"}
            </button>
          </dd>
        </div>
      </dl>
    </section>
  );
}
