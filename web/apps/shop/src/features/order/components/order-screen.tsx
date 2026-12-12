import { Breadcrumbs } from "@/shared/ui/breadcrumbs";
import { notFound } from "next/navigation";
import { connection } from "next/server";
import { TrackPurchase } from "@/features/analytics";
import type { PickupPoint } from "@polivalko/shared/api/types";
import { PaymentPending, PayButton } from "@/features/payment";
import { formatMoney } from "@polivalko/shared/lib/format";
import { getOrderAndReceipts } from "../api/server";
import { isOrderPaid, orderHeading, orderWhere } from "../lib/order-view";
import { GuestCancelOrder } from "./cancel-order";
import { OrderBankTransfer, type BankTransferDetails } from "./order-bank-transfer";
import { OrderFacts } from "./order-facts";
import { OrderHead } from "./order-head";
import { OrderItems } from "./order-items";
import { OrderReceipts } from "./order-receipts";

type OrderScreenProps = {
  params: Promise<{ number: string }>;
  searchParams: Promise<Record<string, string | string[] | undefined>>;
  mailDelivers: () => Promise<boolean>;
  getPickupPoints: () => Promise<PickupPoint[]>;
};

const NOT_FOUND_STATUSES = [400, 401, 403, 404];
const ORDER_NUMBER = /^[A-Za-z0-9-]{1,32}$/;

/**
 * Loads the order before anything streams, so an unknown number or a wrong token answers a real 404
 * (inside Suspense the status would already be 200). The page opts into blocking with `instant = false`.
 */
export async function OrderScreen({ params, searchParams, mailDelivers, getPickupPoints }: OrderScreenProps) {
  await connection();
  const [{ number }, sp] = await Promise.all([params, searchParams]);
  const token = typeof sp.token === "string" ? sp.token : "";
  if (!ORDER_NUMBER.test(number) || !token) notFound();

  const [[{ data: order, response }, receipts], mail] = await Promise.all([getOrderAndReceipts(number, token), mailDelivers()]);
  if (!order) {
    if (NOT_FOUND_STATUSES.includes(response.status)) notFound();
    throw new Error(`API: не вдалося завантажити замовлення, статус ${response.status}`);
  }

  const returnedFromPayment = sp.payment === "return";
  const where = orderWhere(order);
  const points = order.deliveryMethod === "pickup" ? await getPickupPoints().catch(() => []) : [];
  const paid = isOrderPaid(order);
  const payButton = <PayButton number={order.number} token={token} failed={order.paymentStatus === "failed"} amount={formatMoney(order.total)} />;

  return (
    <div className="container order-page">
      <Breadcrumbs current={`Замовлення №${order.number}`} />
      {(paid || (order.paymentMethod !== "card" && order.status !== "cancelled")) && (
        <TrackPurchase
          orderNumber={order.number}
          items={order.items.map((i) => ({ item_id: i.sku, item_name: i.name, price: Number(i.unitPrice.value), quantity: i.quantity }))}
        />
      )}
      <OrderHead order={order} heading={orderHeading(order)} mailDelivers={mail} />

      <div className="order-body">
        <div className="order-body__main">
          {order.canPay && (returnedFromPayment && order.paymentStatus === "pending" ? <PaymentPending>{payButton}</PaymentPending> : payButton)}
          {(order as typeof order & { bankTransfer?: BankTransferDetails | null }).bankTransfer && (
            <OrderBankTransfer
              details={(order as typeof order & { bankTransfer?: BankTransferDetails | null }).bankTransfer!}
              total={order.total}
            />
          )}
          <OrderItems order={order} />

          {receipts && receipts.length > 0 && <OrderReceipts receipts={receipts} />}
        </div>

        <aside className="order-body__side">
          <OrderFacts order={order} where={where} pickupPoints={points} />
          {order.canCancel && <GuestCancelOrder number={order.number} token={token} />}
        </aside>
      </div>
    </div>
  );
}
