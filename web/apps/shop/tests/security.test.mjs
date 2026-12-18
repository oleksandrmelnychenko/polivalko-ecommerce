import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import ts from "typescript";

const here = dirname(fileURLToPath(import.meta.url));

function load(relative, seen = new Map()) {
  const fullPath = resolve(here, relative);
  if (seen.has(fullPath)) return seen.get(fullPath).exports;
  const source = readFileSync(fullPath, "utf8");
  const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText;
  const loaded = { exports: {} };
  seen.set(fullPath, loaded);
  const localRequire = (specifier) => {
    if (specifier.startsWith(".")) {
      return load(resolve(dirname(fullPath), `${specifier}.ts`), seen);
    }
    throw new Error(`Unexpected import ${specifier} in ${fullPath}`);
  };
  new Function("exports", "module", "require", js)(loaded.exports, loaded, localRequire);
  return loaded.exports;
}

test("login return paths stay same-origin after URL normalization", () => {
  const { safeNext } = load("../src/features/customer/lib/login-href.ts");
  for (const path of ["/\t/evil.example", "/\n/evil.example", "/\r/evil.example", "/\\evil.example", "//evil.example", "/folder/..//evil.example", "/%2e%2e//evil.example", "https://evil.example", "/a/../account/login"]) {
    assert.equal(safeNext(path), "/account", path);
  }
  for (const path of ["/account/orders", "/catalog?q=полив", "/account/confirm-email?token=test", "/#section"]) {
    const value = safeNext(path);
    assert.equal(new URL(value, "https://shop.example").origin, "https://shop.example");
    assert.notEqual(value, "/account");
  }
});

test("analytics blocks private, token-bearing, and local URLs while forwarding clean public events", () => {
  const { cleanPageLocation, isAnalyticsAllowedLocation, isPrivateAnalyticsPath } = load("../src/features/analytics/lib/privacy.ts");
  const { track } = load("../src/features/analytics/lib/track.ts");

  for (const path of ["/order", "/order/PV-1", "/account", "/account/reset-password", "/account/confirm-email", "/pay/sandbox/123"]) {
    assert.equal(isPrivateAnalyticsPath(path), true, path);
  }
  for (const path of ["/", "/catalog", "/catalog/shlanhy", "/product/hose-1", "/checkout", "/contacts"]) {
    assert.equal(isPrivateAnalyticsPath(path), false, path);
  }

  // Private, token-bearing, local, or preview URLs must never invoke gtag or create dataLayer.
  for (const href of [
    "https://www.poli-valko.com/order/1?token=secret",
    "https://www.poli-valko.com/account/reset-password?token=secret",
    "https://www.poli-valko.com/catalog?token=leaked",
    "http://localhost:3000/product/hose-1",
    "https://polivalko-preview.vercel.app/product/hose-1",
  ]) {
    globalThis.window = { location: { href }, gtag() { throw new Error(`Unexpected collection for ${href}`); } };
    assert.equal(isAnalyticsAllowedLocation(globalThis.window.location), false, href);
    track("purchase", { transaction_id: "1" });
    assert.equal(globalThis.window.dataLayer, undefined);
  }

  // Public production URLs preserve allowlisted attribution/search params while stripping unknown/PII params.
  const sent = [];
  globalThis.window = {
    location: {
      href: "https://www.poli-valko.com/catalog?q=%D1%88%D0%BB%D0%B0%D0%BD%D0%B3&utm_source=google&fbclid=abc&srsltid=AfmBOoo123&email=user@example.com&page=2",
      origin: "https://www.poli-valko.com",
      hostname: "www.poli-valko.com",
      pathname: "/catalog",
      search: "?q=%D1%88%D0%BB%D0%B0%D0%BD%D0%B3&utm_source=google&fbclid=abc&srsltid=AfmBOoo123&email=user@example.com&page=2",
    },
    gtag(...args) {
      sent.push(args);
    },
  };
  assert.equal(isAnalyticsAllowedLocation(globalThis.window.location), true);
  assert.equal(
    cleanPageLocation(globalThis.window.location),
    "https://www.poli-valko.com/catalog?q=%D1%88%D0%BB%D0%B0%D0%BD%D0%B3&utm_source=google&fbclid=abc&srsltid=AfmBOoo123",
  );
  track("add_to_cart", { currency: "UAH", value: 120 });
  assert.equal(sent.length, 1);
  assert.deepEqual(sent[0], [
    "event",
    "add_to_cart",
    {
      currency: "UAH",
      value: 120,
      page_location: "https://www.poli-valko.com/catalog?q=%D1%88%D0%BB%D0%B0%D0%BD%D0%B3&utm_source=google&fbclid=abc&srsltid=AfmBOoo123",
    },
  ]);

  // Direct product page loads (TrackViewItem before GoogleAnalytics) must bootstrap gtag and queue real Arguments objects.
  const appendedScripts = [];
  globalThis.document = {
    getElementById: () => null,
    createElement: (tag) => ({ tag }),
    head: { appendChild: (node) => appendedScripts.push(node) },
  };
  globalThis.window = {
    location: {
      href: "https://www.poli-valko.com/product/hose-1?srsltid=AfmBOoo123&foo=bar",
      origin: "https://www.poli-valko.com",
      hostname: "www.poli-valko.com",
      pathname: "/product/hose-1",
      search: "?srsltid=AfmBOoo123&foo=bar",
    },
  };
  track("view_item", { currency: "UAH", value: 60 });
  assert.equal(appendedScripts.length, 1);
  assert.equal(appendedScripts[0].src, "https://www.googletagmanager.com/gtag/js?id=G-0XD2ETJM9X");
  assert.equal(globalThis.window.dataLayer.length, 3);
  for (const entry of globalThis.window.dataLayer) {
    assert.equal(Object.prototype.toString.call(entry), "[object Arguments]");
  }
  assert.equal(globalThis.window.dataLayer[0][0], "js");
  assert.equal(globalThis.window.dataLayer[1][0], "config");
  assert.equal(globalThis.window.dataLayer[1][1], "G-0XD2ETJM9X");
  assert.equal(globalThis.window.dataLayer[1][2].page_location, "https://www.poli-valko.com/product/hose-1?srsltid=AfmBOoo123");
  assert.equal(globalThis.window.dataLayer[2][0], "event");
  assert.equal(globalThis.window.dataLayer[2][1], "view_item");
  assert.equal(globalThis.window.dataLayer[2][2].page_location, "https://www.poli-valko.com/product/hose-1?srsltid=AfmBOoo123");

  const gtagSource = readFileSync(resolve(here, "../src/features/analytics/lib/gtag.ts"), "utf8");
  assert.match(gtagSource, /window\.dataLayer\?\.push\(arguments\)/, "gtag must push real Arguments objects so gtag.js processes queued events");
  delete globalThis.document;
  delete globalThis.window;
});

test("payment navigation stays on the supported provider or the relevant shop route", () => {
  const { paymentPageUrl, sandboxReturnUrl } = load("../src/features/payment/lib/payment-url.ts");
  const origin = "http://localhost:8081";
  const sandbox = `${origin}/pay/sandbox/sbx_${"0".repeat(32)}`;
  const vendor = "https://pay.mbnk.biz/p2_example";
  const guest = `${origin}/order/PV-42?token=test&payment=return`;
  const account = `${origin}/account/orders/PV-42?payment=return`;

  assert.equal(paymentPageUrl(sandbox, origin), sandbox);
  assert.equal(paymentPageUrl(vendor, origin), vendor);
  assert.equal(paymentPageUrl("https://pay.monobank.ua/p2_example", origin), "https://pay.monobank.ua/p2_example");
  assert.equal(paymentPageUrl("https://pay.plata.ua/p2_example", origin), "https://pay.plata.ua/p2_example");
  assert.equal(paymentPageUrl("http://pay.mbnk.biz/p2_example", origin), null);
  assert.equal(paymentPageUrl("https://pay.mbnk.biz.evil.test/p2_example", origin), null);
  assert.equal(paymentPageUrl("https://pay.monobank.ua.evil.test/p2_example", origin), null);
  const liqpay = "https://www.liqpay.ua/api/3/checkout?data=eyJ2IjozfQ%3D%3D&signature=abc%3D";
  assert.equal(paymentPageUrl(liqpay, origin), liqpay);
  assert.equal(paymentPageUrl("https://www.liqpay.ua/api/request?data=x&signature=y", origin), null);
  assert.equal(paymentPageUrl("https://liqpay.ua.example.test/api/3/checkout?data=x&signature=y", origin), null);
  assert.equal(paymentPageUrl("https://example.test/checkout", origin), null);
  assert.equal(paymentPageUrl(guest, origin), null);
  assert.equal(sandboxReturnUrl(guest, origin, "PV-42"), guest);
  assert.equal(sandboxReturnUrl(account, origin, "PV-42"), account);
  assert.equal(sandboxReturnUrl(account, origin, "PV-43"), null);
  assert.equal(sandboxReturnUrl(vendor, origin, "PV-42"), null);
});

test("shared safe-url helpers reject javascript:, credentialed URLs, and protocol-relative open redirects", () => {
  const { safeExternalUrl, safeHttpUrl, safeInternalPath, safeSiteOrHttpUrl } = load("../../../packages/shared/lib/safe-url.ts");
  assert.equal(safeHttpUrl("https://www.poli-valko.com/catalog"), "https://www.poli-valko.com/catalog");
  assert.equal(safeHttpUrl("http://example.com/a"), "http://example.com/a");
  for (const bad of ["javascript:alert(1)", "data:text/html,<svg>", "vbscript:msgbox", "https://user:pass@example.com/", "//evil.example", "viber://chat?number=1"]) {
    assert.equal(safeHttpUrl(bad), null, `safeHttpUrl must reject ${bad}`);
  }
  assert.equal(safeExternalUrl("viber://chat?number=%2B380501234567", ["viber:"]), "viber://chat?number=%2B380501234567");
  assert.equal(safeExternalUrl("javascript:alert(1)", ["viber:"]), null);

  assert.equal(safeInternalPath("/catalog/shlanhy?page=2"), "/catalog/shlanhy?page=2");
  for (const bad of ["//evil.example", "/\\evil.example", "https://evil.example", "catalog", "/\n/evil"]) {
    assert.equal(safeInternalPath(bad), null, `safeInternalPath must reject ${bad}`);
  }
  assert.equal(safeSiteOrHttpUrl("//evil.example"), null);
  assert.equal(safeSiteOrHttpUrl("/catalog"), "/catalog");
  assert.equal(safeSiteOrHttpUrl("https://poli-valko.com/x"), "https://poli-valko.com/x");
});

test("Meta Pixel only sends consented storefront events with SKU and amount", (t) => {
  const { setPixel, trackPixel, purchaseConsent } = load("../src/features/analytics/lib/meta-pixel.ts");
  const id = "123456789012345";
  const scripts = [];
  const location = { hostname: "poli-valko.com", pathname: "/checkout", search: "" };
  const previous = { window: globalThis.window, document: globalThis.document };
  t.after(() => Object.assign(globalThis, previous));
  globalThis.window = { location };
  globalThis.document = { createElement: () => ({}), head: { appendChild: node => scripts.push(node) } };
  const params = { transaction_id: "123", value: 510, email: "private", items: [
    { item_id: "T-123", item_name: "private", price: 255, quantity: 2 },
  ] };
  trackPixel("purchase", params);
  trackPixel("generate_lead", params);
  setPixel("bad");
  for (const pathname of ["/order/1", "/account", "/pay"]) {
    location.pathname = pathname;
    setPixel(id);
  }
  location.pathname = "/checkout";
  location.search = "?token=private";
  setPixel(id);
  location.search = "";
  location.hostname = "preview.vercel.app";
  setPixel(id);
  assert.equal(scripts.length, 0);
  location.hostname = "poli-valko.com";
  setPixel(id);
  setPixel(id);
  assert.equal(scripts.length, 1);
  assert.equal(scripts[0].src, "https://connect.facebook.net/en_US/fbevents.js");
  document.cookie = "_fbp=fb.1.1700000000000.12345";
  assert.deepEqual(purchaseConsent(), {});
  window.localStorage = { getItem: key => key === "pv-meta-consent-v2-" + id ? "yes" : null };
  assert.deepEqual(purchaseConsent(), { consentedPixelId: id, metaBrowserId: "fb.1.1700000000000.12345" });
  document.cookie = "_fbp=invalid";
  assert.deepEqual(purchaseConsent(), {});
  location.pathname = "/contacts";
  location.hash = "#request";
  location.search = "?direction=irrigation";
  trackPixel("generate_lead", { phone: "private", service_direction: "irrigation" });
  location.hash = "#private";
  trackPixel("generate_lead", params);
  location.hash = "#request";
  location.search = "?token=private";
  trackPixel("generate_lead", params);
  location.hash = "";
  location.search = "";
  location.pathname = "/checkout";
  for (const name of ["view_item", "add_to_cart", "begin_checkout", "purchase"]) trackPixel(name, params);
  location.pathname = "/order/1";
  trackPixel("purchase", params);
  setPixel("");
  location.pathname = "/checkout";
  trackPixel("purchase", params);
  trackPixel("generate_lead", params);
  const events = window.fbq.queue.filter(args => args[0] === "trackSingle");
  assert.deepEqual(events.map(args => args[2]), ["PageView", "Lead", "ViewContent", "AddToCart", "InitiateCheckout", "Purchase"]);
  assert.deepEqual(events[1], ["trackSingle", id, "Lead"]);
  assert.deepEqual(events.at(-1).slice(3), [{
    content_type: "product", content_ids: ["T-123"], contents: [{ id: "T-123", quantity: 2, item_price: 255 }],
    currency: "UAH", value: 510,
  }, { eventID: "order-123" }]);
  assert.equal(JSON.stringify(events).includes("private"), false);
});
