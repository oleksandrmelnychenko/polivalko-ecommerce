import type { OrderStatus, PaymentStatus } from "../api/types";

export const orderStatusLabel: Record<OrderStatus, string> = {
  new: "Нове",
  awaitingConfirmation: "Очікує підтвердження",
  confirmed: "Підтверджене",
  awaitingPayment: "Очікує оплати",
  paid: "Оплачене",
  shipped: "Відправлене",
  readyForPickup: "Готове до видачі",
  completed: "Виконане",
  cancelled: "Скасоване",
};

export const paymentStatusLabel: Record<PaymentStatus, string> = {
  notRequired: "Оплата під час отримання",
  pending: "Очікує оплати",
  succeeded: "Оплачено",
  failed: "Оплата не пройшла",
  partiallyRefunded: "Частково повернено",
  refunded: "Кошти повернено",
};

export const paymentMethodLabel: Record<string, string> = {
  card: "Карткою онлайн",
  cash_on_delivery: "Післяплата",
  pay_on_pickup: "У магазині під час самовивозу",
  bank_transfer: "За реквізитами (IBAN)",
};

export const deliveryMethodLabel: Record<string, string> = {
  nova_poshta: "Нова пошта",
  nova_poshta_courier: "Кур’єр Нової пошти",
  pickup: "Самовивіз",
};

export const serviceRequestStatusLabel: Record<string, string> = {
  new: "Нова",
  inProgress: "У роботі",
  done: "Виконана",
};

export const refundStatusLabel: Record<string, string> = {
  pending: "Опрацьовується",
  succeeded: "Виконано",
  failed: "Не виконано",
};

export const receiptKindLabel: Record<string, string> = {
  sell: "Чек продажу",
  return: "Чек повернення",
};
