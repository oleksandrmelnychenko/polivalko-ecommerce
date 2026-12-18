import { codBalance } from "../lib/delivery";
import type { ReactNode } from "react";
import { formatMoney } from "@polivalko/shared/lib/format";
import type { Quote } from "@polivalko/shared/api/types";
import { PhoneIcon, StoreIcon, TruckIcon, WalletIcon } from "@polivalko/shared/ui/icons";
import type { FieldProps } from "../lib/field-props";
import { CheckoutOptions, type CheckoutOption } from "./checkout-options";
import { CheckoutStep } from "./checkout-step";

type PaymentOption = Quote["deliveryMethods"][number]["paymentMethods"][number];

const PAYMENT: Record<string, { icon: ReactNode; note: string }> = {
  card: { icon: <WalletIcon />, note: "Одразу після оформлення" },
  bank_transfer: { icon: <WalletIcon />, note: "Переказ на рахунок IBAN після оформлення" },
  cash_on_delivery: { icon: <TruckIcon />, note: "Під час отримання посилки" },
  pay_on_pickup: { icon: <StoreIcon />, note: "Коли забираєте замовлення" },
};

const CARD_PREFIX = "card:";

export function CheckoutPayment({
  postomat,
  unavailable,
  requiresConfirmation = false,
  paymentOptions,
  prepayment,
  effectivePayment,
  setPayment,
  cardProvider,
  setCardProvider,
  fieldError,
}: Pick<FieldProps, "fieldError"> & {
  postomat: boolean;
  unavailable: boolean;
  requiresConfirmation?: boolean;
  paymentOptions: PaymentOption[];
  prepayment?: Quote["codPrepayment"];
  effectivePayment: string;
  setPayment: (code: string) => void;
  cardProvider: string | null;
  setCardProvider: (code: string) => void;
}) {
  const cardTiming = requiresConfirmation ? "Після підтвердження менеджером" : "Одразу після оформлення";
  const bankTiming = requiresConfirmation ? "Після підтвердження менеджером" : "Переказ на рахунок IBAN після оформлення";
  const full = prepayment && Number(prepayment.onDelivery.value) === 0;
  const canPrepayOnline = paymentOptions.some((p) => p.code === "card");
  const codTiming = prepayment
    ? `${formatMoney(prepayment.required)}${canPrepayOnline ? " онлайн" : ""} до відправлення${full ? "" : (postomat ? ". " : ", ") + codBalance(formatMoney(prepayment.onDelivery), postomat)}. ${requiresConfirmation ? "Оплата після підтвердження менеджером." : "Доставка оплачується окремо."}`
    : "До 200 грн включно — повна оплата, понад 200 грн — передоплата 200 грн.";
  // With more than one bank, online payment opens as one row per bank.
  const options: CheckoutOption[] = paymentOptions.flatMap((p): CheckoutOption[] =>
    p.code === "card" && (p.providers?.length ?? 0) > 1
      ? (p.providers ?? []).map((provider) => ({
          code: `${CARD_PREFIX}${provider.code}`,
          title: provider.code === "wallet" ? provider.name : `Онлайн: ${provider.name}`,
          icon: provider.code === "wallet" ? <PhoneIcon /> : <WalletIcon />,
          notes: [provider.hint, cardTiming],
        }))
      : [{
          code: p.code,
          title: p.code !== "cash_on_delivery" ? p.name : full ? "Повна оплата до відправлення" : postomat ? "Післяплата в поштоматі" : p.name,
          icon: PAYMENT[p.code]?.icon ?? <WalletIcon />,
          notes: [p.code === "card" ? cardTiming : p.code === "bank_transfer" ? bankTiming : p.code === "cash_on_delivery" ? codTiming : (PAYMENT[p.code]?.note ?? "")],
        }],
  );
  const value = effectivePayment === "card" && cardProvider && options.some((o) => o.code === `${CARD_PREFIX}${cardProvider}`) ? `${CARD_PREFIX}${cardProvider}` : effectivePayment;

  function choose(code: string) {
    if (code.startsWith(CARD_PREFIX)) {
      setPayment("card");
      setCardProvider(code.slice(CARD_PREFIX.length));
    } else {
      setPayment(code);
    }
  }

  return (
    <CheckoutStep id="payment-title" icon={<WalletIcon />} title="Оплата" hint="Способи залежать від обраної доставки">
      <CheckoutOptions name="payment" legend="Спосіб оплати" options={options} value={value} onChange={choose} />
      {unavailable && <p className="notice">Для цього способу отримання оплата зараз недоступна.</p>}
      {fieldError("payment.method")}
    </CheckoutStep>
  );
}
