import { isAnalyticsAllowedLocation } from "./privacy";
import type { AnalyticsEvent, AnalyticsItem } from "./track";

const EVENTS = {
  view_item: "ViewContent",
  add_to_cart: "AddToCart",
  begin_checkout: "InitiateCheckout",
  purchase: "Purchase",
} as const;

type Pixel = ((...args: unknown[]) => void) & {
  callMethod?: (...args: unknown[]) => void;
  queue: unknown[][];
  push: Pixel;
  loaded: boolean;
  version: string;
  disablePushState: boolean;
};
declare global {
  interface Window { fbq?: Pixel; _fbq?: Pixel }
}

export function pixelAllowed(id: string) {
  return /^[0-9]{10,20}$/.test(id) && typeof window !== "undefined" &&
    ["www.poli-valko.com", "poli-valko.com"].includes(window.location.hostname) &&
    isAnalyticsAllowedLocation(window.location) &&
    (!window.location.hash || (window.location.pathname === "/contacts" && window.location.hash === "#request"));
}

let initialized = "";
let active = "";
let lastPage = "";
export function setPixel(id: string) {
  if (!id) {
    if (active) window.fbq?.("consent", "revoke");
    active = lastPage = "";
    return;
  }
  if (!pixelAllowed(id)) return;
  try {
    if (!window.fbq) {
      const fbq: Pixel = Object.assign(function (...args: unknown[]) {
        if (fbq.callMethod) fbq.callMethod(...args);
        else fbq.queue.push(args);
      }, { queue: [] as unknown[][], loaded: true, version: "2.0", disablePushState: true }) as Pixel;
      fbq.push = fbq;
      window.fbq = window._fbq = fbq;
      const script = document.createElement("script");
      script.async = true;
      script.src = "https://connect.facebook.net/en_US/fbevents.js";
      document.head.appendChild(script);
    }
    const starting = active !== id;
    if (starting) {
      window.fbq("consent", "grant");
      if (initialized !== id) {
        window.fbq("set", "autoConfig", false, id);
        window.fbq("init", id);
        initialized = id;
      }
      active = id;
    }
    const page = window.location.pathname + window.location.search;
    if (page !== lastPage) {
      lastPage = page;
      window.fbq("trackSingle", id, "PageView");
    }
    if (starting) window.dispatchEvent?.(new Event("pv-pixel-ready"));
  } catch { /* Tracking is optional. */ }
}

export function purchaseConsent() {
  if (!pixelAllowed(active)) return {};
  try {
    if (window.localStorage.getItem("pv-meta-consent-v2-" + active) !== "yes") return {};
    const browser = document.cookie.match(/(?:^|;\s*)_fbp=(fb\.\d\.\d{13}\.\d{1,32})(?:;|$)/)?.[1];
    if (browser) return { consentedPixelId: active, metaBrowserId: browser };
  } catch { /* Consent not available. */ }
  return {};
}

export function trackPixel(event: AnalyticsEvent, params: Record<string, unknown>) {
  if (!pixelAllowed(active)) return;
  if (event === "generate_lead") {
    // Do not send contact details or the contents of the request.
    try {
      window.fbq?.("trackSingle", active, "Lead");
    } catch { /* A blocked pixel must not change a successful submission. */ }
    return;
  }
  const items = params.items as AnalyticsItem[];
  if (!Array.isArray(items) || !items.length || !Number.isFinite(params.value)) return;
  const payload = {
    content_type: "product",
    content_ids: items.map(i => i.item_id),
    contents: items.map(i => ({ id: i.item_id, quantity: i.quantity, item_price: i.price })),
    currency: "UAH",
    value: Math.round(Number(params.value) * 100) / 100,
  };
  const options = event === "purchase" ? [{ eventID: "order-" + params.transaction_id }] : [];
  try {
    window.fbq?.("trackSingle", active, EVENTS[event], payload, ...options);
  } catch { /* An ad blocker must never prevent checkout. */ }
}
