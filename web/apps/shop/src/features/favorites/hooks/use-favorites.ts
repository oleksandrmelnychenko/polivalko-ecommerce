"use client";

import { useCallback, useEffect, useSyncExternalStore } from "react";
import { useCustomer } from "@/features/customer";
import { getFavorites, getServerFavorites, loadFavorites, resetFavorites, subscribeFavorites } from "../lib/favorites-store";
import { isGuestFavorite, subscribeGuestProduct } from "../lib/guest-favorites";

const NONE: ReadonlySet<string> = new Set();

export function useFavorites() {
  const customer = useCustomer();
  const favorites = useSyncExternalStore(subscribeFavorites, getFavorites, getServerFavorites);
  const owner = customer.me?.id ?? null;

  useEffect(() => {
    if (owner) void loadFavorites(owner);
    else resetFavorites();
  }, [owner, customer.status]);

  const ready = owner !== null && favorites.owner === owner;
  return { status: customer.status, owner, ready, ids: ready ? favorites.ids : NONE };
}

/** Narrow primitive-boolean subscription so toggling one favorite only re-renders that product's button. */
export function useIsFavorite(productId: string) {
  const customer = useCustomer();
  const owner = customer.me?.id ?? null;

  useEffect(() => {
    if (owner) void loadFavorites(owner);
    else resetFavorites();
  }, [owner, customer.status]);

  const signedInOn = useSyncExternalStore(
    subscribeFavorites,
    () => {
      if (!owner) return false;
      const current = getFavorites();
      return current.owner === owner && current.ids.has(productId);
    },
    () => false,
  );
  const guest = customer.status === "guest";
  const subscribeGuest = useCallback(
    (notify: () => void) => guest ? subscribeGuestProduct(productId, notify) : () => {},
    [guest, productId],
  );
  const guestOn = useSyncExternalStore(
    subscribeGuest,
    () => guest && isGuestFavorite(productId),
    () => false,
  );

  return {
    status: customer.status,
    owner,
    on: customer.status === "guest" ? guestOn : signedInOn,
  };
}
