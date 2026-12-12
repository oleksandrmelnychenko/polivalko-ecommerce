import { browserApi } from "@polivalko/shared/api/browser";

export function postGuestCancelOrder(number: string, token: string, reason?: string | null) {
  return browserApi.POST("/api/v1/orders/{number}/cancel", {
    params: { path: { number } },
    body: { token, reason: reason?.trim() || null },
  });
}
