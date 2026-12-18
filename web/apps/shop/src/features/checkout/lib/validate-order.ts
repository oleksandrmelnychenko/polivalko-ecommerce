import type { CreateOrderRequest } from "@polivalko/shared/api/types";
import { contactErrors } from "@polivalko/shared/lib/orderContact";
import { readContact } from "./order-request";

export function validateOrder(request: CreateOrderRequest, form: FormData, branchOnly = false) {
  const errors: Record<string, string> = {};
  for (const scope of ["customer", "recipient"] as const) {
    if (scope === "recipient" && !request.recipient) continue;
    const issues = contactErrors(readContact(form, scope), request[scope]?.phone ?? "");
    for (const [key, message] of Object.entries(issues)) errors[scope + "." + key] = message;
  }
  const email = request.customer?.email?.trim();
  if (!email && request.invoiceRequested) errors["customer.email"] = "Вкажіть електронну пошту для рахунку.";
  if (email && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) errors["customer.email"] = "Вкажіть коректну адресу електронної пошти.";
  const delivery = request.delivery;
  if (!delivery?.method) errors["delivery.method"] = "Оберіть спосіб отримання.";
  if (delivery?.method === "nova_poshta" || delivery?.method === "nova_poshta_courier") {
    if (!delivery.settlementRef) errors["delivery.settlementRef"] = "Оберіть населений пункт зі списку.";
    if (delivery.method === "nova_poshta" && !delivery.warehouseRef) errors["delivery.warehouseRef"] = branchOnly ? "Оберіть відділення." : "Оберіть відділення або поштомат.";
    if (delivery.method === "nova_poshta_courier") {
      if (!delivery.address?.street?.trim()) errors["delivery.address.street"] = "Вкажіть вулицю.";
      if (!delivery.address?.house?.trim()) errors["delivery.address.house"] = "Вкажіть номер будинку.";
    }
  }
  if (!request.payment?.method) errors["payment.method"] = "Оберіть спосіб оплати.";
  if ((request.comment?.length ?? 0) > 1000) errors.comment = "Коментар має бути не довшим за 1000 символів.";
  if (!request.acceptOffer) errors.acceptOffer = "Підтвердіть згоду з умовами публічної оферти.";
  return errors;
}
