import { refreshChangedSession, refreshSession, SESSION_SIGNAL } from "@/features/customer";
import { MAX_QUANTITY } from "@/shared/lib/quantity";
import { CartWriteUnavailable, openCart, saveCart, type ServerCart } from "../api/server-cart";

export type CartLine = {
  productId: string; quantity: number; name: string; slug: string; sku: string; byMetre?: boolean; oldPrice?: string; internalCode?: string | null; supplierSku?: string | null; price: string; imageUrl: string | null;
};
export type CartProduct = Omit<CartLine, "quantity">;
type Change = (lines: CartLine[]) => CartLine[];
export const clamp = (n: number) => Math.min(Math.max(Math.round(n), 1), MAX_QUANTITY);
export const EMPTY: CartLine[] = [];
export const INITIAL = { lines: EMPTY, ready: false, saving: false, error: null as string | null, cart: null as ServerCart | null, owner: null as string | null };
let snapshot = INITIAL;
let generation = 0;
let queue: Promise<void> = Promise.resolve();
let early: Change[] = [];
let timer: ReturnType<typeof setTimeout> | null = null;
const desired = new Map<string, number>();
let sending: Map<string, number> | null = null;
type WriteAttempt = { cartId: string; revision: number; sent: CartLine[]; wanted: CartLine[] };
let failedWrite: WriteAttempt | null = null;
const DRAFT_KEY = "pv-cart-quantities-v1";
const listeners = new Set<() => void>();
const SIGNAL = "pv-cart-sync-v2";
export const CART_HINT_COOKIE = "pv_cart_hint";
const CART_HINT_RE = /(?:^|;\s*)pv_cart_hint=1(?:;|$)/;
const SESSION_HINT_RE = /(?:^|;\s*)pv_customer_hint=1(?:;|$)/;
const QUANTITY_DELAY = 400;

function hasSessionHintCookie(): boolean {
  try {
    return typeof document !== "undefined" && SESSION_HINT_RE.test(document.cookie ?? "");
  } catch {
    return false;
  }
}

function hasCartHint(): boolean {
  try {
    return typeof document !== "undefined" && CART_HINT_RE.test(document.cookie ?? "");
  } catch {
    return false;
  }
}

function writeCartHint(present: boolean) {
  try {
    if (typeof document === "undefined") return;
    const secure = typeof window !== "undefined" && window.location?.protocol === "https:" ? "; Secure" : "";
    document.cookie = present
      ? `${CART_HINT_COOKIE}=1; Path=/; SameSite=Lax; Max-Age=2592000${secure}`
      : `${CART_HINT_COOKIE}=; Path=/; SameSite=Lax; Max-Age=0${secure}`;
  } catch {}
}

function isCartRoute(): boolean {
  try {
    const pathname = typeof window !== "undefined" ? window.location?.pathname : undefined;
    return typeof pathname === "string" && (pathname === "/cart" || pathname.startsWith("/cart/") || pathname === "/checkout" || pathname.startsWith("/checkout/"));
  } catch {
    return false;
  }
}

function canSkipGuestCartBootstrap(): boolean {
  return typeof document !== "undefined" && !hasCartHint() && !isCartRoute();
}

// All product buttons read the same immutable lines during one store update.
const quantities = new Map<string, number>();
function publish(next: typeof INITIAL) {
  if (snapshot.lines !== next.lines) {
    quantities.clear();
    for (const line of next.lines) quantities.set(line.productId, line.quantity);
  }
  snapshot = next;
  listeners.forEach((l) => l());
}

export function getItemQuantity(owner: string | null, productId: string): number {
  return snapshot.owner === owner ? quantities.get(productId) ?? 0 : 0;
}
function withDesired(lines: CartLine[]) {
  return desired.size === 0 ? lines : lines.map((l) => ({ ...l, quantity: desired.get(l.productId) ?? l.quantity }));
}
function dropPending() { if (timer) clearTimeout(timer); timer = null; desired.clear(); }
function rememberQuantities() {
  try {
    if (failedWrite && !desired.size) return;
    const cart = snapshot.cart;
    if (!cart || !desired.size) {
      sessionStorage.removeItem(DRAFT_KEY);
      return;
    }
    sessionStorage.setItem(DRAFT_KEY, JSON.stringify({
      owner: snapshot.owner, cartId: cart.id, revision: cart.revision,
      quantities: Object.fromEntries(desired), sending: sending && Object.fromEntries(sending),
    }));
  } catch { /* Browsers may disable storage. The active tab can still save normally. */ }
}

function restoreQuantities(cart: ServerCart) {
  try {
    const raw = sessionStorage.getItem(DRAFT_KEY);
    if (!raw) return;
    const draft = JSON.parse(raw);
    if (draft.owner !== snapshot.owner || draft.cartId !== cart.id) return;
    const sameRevision = draft.revision === cart.revision;
    // A request from the closing page may already have committed. Only replay its subsequent edits
    // if that one write accounts for the new revision and the saved lines still match it.
    const previousWriteCommitted = cart.revision === draft.revision + 1 && draft.sending &&
      Object.entries(draft.sending).every(([id, quantity]) => cart.items.some(item => item.productId === id && item.quantity === quantity));
    if (!sameRevision && !previousWriteCommitted) return;
    for (const item of cart.items) {
      const quantity = draft.quantities[item.productId];
      if (Number.isSafeInteger(quantity) && quantity === clamp(quantity) && quantity !== item.quantity) {
        desired.set(item.productId, quantity);
      }
    }
  } catch { /* Ignore obsolete or malformed drafts. */ }
}
function sameQuantities(items: ServerCart["items"], lines: CartLine[]) {
  if (items.length !== lines.length) return false;
  const quantities = new Map(items.map(item => [item.productId, item.quantity]));
  return lines.every(line => quantities.get(line.productId) === line.quantity);
}
function accept(cart: ServerCart) {
  if (failedWrite && (cart.id !== failedWrite.cartId || cart.revision !== failedWrite.revision)) {
    // A lost response may hide a committed PUT. Only a matching write permits retrying later local edits.
    if (cart.id === failedWrite.cartId && cart.revision === failedWrite.revision + 1 &&
        sameQuantities(cart.items, failedWrite.sent) && !sameQuantities(cart.items, failedWrite.wanted)) {
      failedWrite.revision = cart.revision;
    } else failedWrite = null;
  }
  const opening = !snapshot.cart;
  if (opening) restoreQuantities(cart);
  for (const id of [...desired.keys()]) if (!cart.items.some((i) => i.productId === id)) desired.delete(id);
  writeCartHint(cart.items.length > 0);
  publish({ ...snapshot, ready: true, saving: desired.size > 0, error: failedWrite ? snapshot.error : null, cart, lines: withDesired(cart.items.map((i) => ({
    productId: i.productId, quantity: i.quantity, name: i.name, slug: i.slug, sku: i.sku,
    internalCode: i.internalCode, supplierSku: i.supplierSku,
    price: i.unitPrice.value, byMetre: i.byMetre, oldPrice: i.oldPrice?.value, imageUrl: i.imageUrl ?? null,
  }))) });
  rememberQuantities();
  if (opening && desired.size > 0) flushQuantities();
}
export const getSnapshot = () => snapshot;
export function subscribe(listener: () => void) { listeners.add(listener); return () => { listeners.delete(listener); }; }
function signal() { try { localStorage.setItem(SIGNAL, crypto.randomUUID()); } catch {} }
export function connect(nextOwner: string) {
  if (snapshot.owner === nextOwner) return;
  const current = ++generation;
  dropPending();
  sending = null;
  failedWrite = null;
  const changes = early;
  early = [];
  if (nextOwner === "guest" && changes.length === 0 && canSkipGuestCartBootstrap()) {
    publish({ ...INITIAL, ready: true, owner: nextOwner });
    queue = Promise.resolve();
    return;
  }
  publish({ ...INITIAL, owner: nextOwner });
  queue = openCart(nextOwner === "guest" ? null : nextOwner).then((cart) => {
    if (current === generation) accept(cart);
  }).catch(() => {
    if (current === generation) publish({ ...snapshot, error: "Не вдалося завантажити кошик. Спробуйте ще раз." });
  });
  changes.forEach(update);
}
export function refreshCart(retryWrite = false) {
  const current = generation;
  queue = queue.then(async () => {
    if (current !== generation || !snapshot.owner) return;
    try {
      const cart = await openCart(snapshot.owner === "guest" ? null : snapshot.owner);
      if (current !== generation) return;
      // Pending quantities belong to the revision the user saw, not a replacement from another tab.
      const previous = snapshot.cart;
      const conflict = desired.size > 0 && previous &&
        (previous.id !== cart.id || previous.revision !== cart.revision);
      if (conflict) dropPending();
      accept(cart);
      if (conflict) {
        publish({ ...snapshot, error: "Кошик змінився в іншій вкладці. Перевірте кількість товарів." });
        return;
      }
      const retry = failedWrite;
      if (retryWrite && retry) run(() => withDesired(retry.wanted), retry);
    }
    catch { if (current === generation) publish({ ...snapshot, error: "Не вдалося оновити кошик. Перевірте з’єднання." }); }
  });
  return retryWrite ? queue.then(() => queue) : queue;
}
export async function settledCart() {
  const current = generation;
  let pending: Promise<void>;
  do {
    flushQuantities();
    pending = queue;
    await pending;
    if (current !== generation) throw new Error("Сеанс змінився. Перевірте кошик ще раз.");
  } while (desired.size > 0 || pending !== queue);
  if (!snapshot.ready || snapshot.error || !snapshot.cart) throw new Error("Кошик ще не збережено на сервері.");
  return snapshot.cart;
}
export function watchCart() {
  const syncSession = async (load: typeof refreshSession) => {
    const session = await load();
    if (session.status === "unknown") return;
    const owner = session.me?.id ?? "guest";
    if (owner === snapshot.owner) await refreshCart();
    else connect(owner);
  };
  const focus = () => {
    if (snapshot.owner === "guest" && !snapshot.cart && canSkipGuestCartBootstrap() && !hasSessionHintCookie()) return;
    void syncSession(refreshSession);
  };
  const storage = (event: StorageEvent) => {
    if (event.key === SIGNAL) void syncSession(refreshSession);
    if (event.key === SESSION_SIGNAL) void syncSession(refreshChangedSession);
  };
  window.addEventListener("storage", storage);
  window.addEventListener("focus", focus);
  return () => { window.removeEventListener("storage", storage); window.removeEventListener("focus", focus); };
}
function run(change: Change | null, retry?: WriteAttempt) {
  const current = generation;
  const owner = snapshot.owner === "guest" ? null : snapshot.owner;
  let attempt: WriteAttempt | null = null;
  queue = queue.then(async () => {
    if (current !== generation) return;
    if (!change && desired.size === 0) return;
    if (!snapshot.cart) {
      const opened = await openCart(owner);
      if (current !== generation) return;
      accept(opened);
    }
    const cart = snapshot.cart;
    if (!cart) throw new Error("Кошик недоступний.");
    if (retry && (cart.id !== retry.cartId || cart.revision !== retry.revision || failedWrite !== retry)) return;
    if (!change && sameQuantities(cart.items, snapshot.lines)) {
      dropPending();
      rememberQuantities();
      publish({ ...snapshot, saving: false });
      return;
    }
    failedWrite = null;
    const sent = new Map(desired);
    const lines = change ? change(snapshot.lines) : snapshot.lines;
    attempt = { cartId: cart.id, revision: cart.revision, sent: lines, wanted: lines };
    const items = lines.map(({ productId, quantity }) => ({ productId, quantity }));
    sending = sent.size ? sent : null;
    rememberQuantities();
    publish({ ...snapshot, saving: true, error: null });
    const saved = await saveCart(cart, items, owner);
    if (current !== generation) return;
    sending = null;
    sent.forEach((quantity, id) => { if (desired.get(id) === quantity) desired.delete(id); });
    accept(saved);
    signal();
    if (desired.size > 0 && !timer) timer = setTimeout(flushQuantities, QUANTITY_DELAY);
  }).catch(async (error: unknown) => {
    if (current !== generation) return;
    if (error instanceof CartWriteUnavailable && attempt)
      failedWrite = { ...attempt, wanted: withDesired(attempt.wanted) };
    dropPending();
    sending = null;
    rememberQuantities();
    try { const fresh = await openCart(owner); if (current === generation) accept(fresh); } catch {}
    if (current === generation) publish({ ...snapshot, saving: false, error: error instanceof Error ? error.message : "Не вдалося зберегти кошик." });
  });
}
export function update(change: Change) {
  if (!snapshot.owner) { early.push(change); return; }
  run(change);
}
export function addLines(additions: readonly CartLine[]) {
  if (!additions.length) return;
  update((current) => {
    const byId = new Map(current.map(line => [line.productId, line]));
    for (const line of additions) {
      const existing = byId.get(line.productId);
      byId.set(line.productId, { ...line, quantity: clamp((existing?.quantity ?? 0) + line.quantity) });
    }
    return [...byId.values()];
  });
}
export function setQuantity(productId: string, quantity: number) {
  const line = snapshot.lines.find((l) => l.productId === productId);
  const next = clamp(quantity);
  if (!line || !Number.isFinite(next) || next === line.quantity) return;
  desired.set(productId, next);
  rememberQuantities();
  publish({ ...snapshot, saving: true, error: null, lines: withDesired(snapshot.lines) });
  if (timer) clearTimeout(timer);
  timer = setTimeout(flushQuantities, QUANTITY_DELAY);
}
export function flushQuantities() {
  if (timer) clearTimeout(timer);
  timer = null;
  if (desired.size > 0) run(null);
}
