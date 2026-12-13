const prefix = "polivalko.favorite.v1.";
const changeEvent = "polivalko:favorite";

export function isGuestFavorite(id: string) {
  try {
    return localStorage.getItem(prefix + id) === "1";
  } catch {
    return false;
  }
}

export function toggleGuestFavorite(id: string) {
  try {
    if (isGuestFavorite(id)) localStorage.removeItem(prefix + id);
    else localStorage.setItem(prefix + id, "1");
  } catch {
    return false;
  }
  notifyProduct(id);
  window.dispatchEvent(new Event(changeEvent));
  return true;
}

const byProduct = new Map<string, Set<() => void>>();

function notifyProduct(id: string) {
  byProduct.get(id)?.forEach(notify => notify());
}

function onProductStorage(event: StorageEvent) {
  if (event.key === null) {
    byProduct.forEach(listeners => listeners.forEach(notify => notify()));
  } else if (event.key.startsWith(prefix)) {
    notifyProduct(event.key.slice(prefix.length));
  }
}

export function subscribeGuestProduct(id: string, notify: () => void) {
  if (!byProduct.size) window.addEventListener("storage", onProductStorage);
  const listeners = byProduct.get(id) ?? new Set<() => void>();
  byProduct.set(id, listeners);
  listeners.add(notify);
  return () => {
    listeners.delete(notify);
    if (!listeners.size) byProduct.delete(id);
    if (!byProduct.size) window.removeEventListener("storage", onProductStorage);
  };
}

export function subscribeGuestFavorites(notify: () => void) {
  function onStorage(event: StorageEvent) {
    if (event.key === null || event.key.startsWith(prefix)) notify();
  }
  window.addEventListener("storage", onStorage);
  window.addEventListener(changeEvent, notify);
  return () => {
    window.removeEventListener("storage", onStorage);
    window.removeEventListener(changeEvent, notify);
  };
}

export function guestFavoriteKeys(): string {
  try {
    return Object.keys(localStorage)
      .filter(key => key.startsWith(prefix) && localStorage.getItem(key) === "1")
      .map(key => key.slice(prefix.length))
      .sort().join(",");
  } catch {
    return "";
  }
}
