"use client";

import { useEffect, useEffectEvent, useRef, useState, type RefObject } from "react";
import { getAddresses, postAddress, useCustomer, withAccountCsrf, withActiveSession, type CustomerAddress } from "@/features/customer";
import type { CreateOrderRequest } from "@polivalko/shared/api/types";
import { getWarehouses } from "../api/client";
import { contactParts } from "@polivalko/shared/lib/orderContact";

const ADDRESS_LIMIT = 10;

function fillEmpty(form: HTMLFormElement, name: string, value: string | null) {
  const input = form.elements.namedItem(name);
  if (value && input instanceof HTMLInputElement && !input.value) input.value = value;
}

export function useCheckoutAccount(formRef: RefObject<HTMLFormElement | null>, hasForm: boolean, apply: (address: CustomerAddress | null) => void, restriction?: string) {
  const customer = useCustomer();
  const [addresses, setAddresses] = useState<CustomerAddress[] | null>(null);
  const [verified, setVerified] = useState<{ list: CustomerAddress[]; ids: Set<string> } | null>(null);
  const [chosen, setChosen] = useState("new");
  const interacted = useRef(false);
  const owner = customer.me?.id ?? null;

  useEffect(() => {
    const form = formRef.current;
    const me = customer.me;
    if (!hasForm || !form || !me) return;
    const parts = contactParts(me.name ?? "");
    for (const [key, part] of Object.entries(parts)) fillEmpty(form, "customer." + key, part);
    fillEmpty(form, "phone", me.phone);
    fillEmpty(form, "email", me.email);
  }, [formRef, hasForm, customer.me]);

  const applyDefault = useEffectEvent((list: CustomerAddress[]) => {
    if (interacted.current) return;
    const preferred = list.find((a) => a.isDefault);
    if (!preferred) return;
    setChosen(preferred.id);
    apply(preferred);
  });

  useEffect(() => {
    if (!owner) return;
    let cancelled = false;
    void withActiveSession(getAddresses, owner).then(({ data }) => {
      if (cancelled || !data) return;
      setAddresses(data);
      applyDefault(data);
    }).catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [owner]);

  // Saved addresses don't contain a warehouse type. Only offer verified branches for bulky goods.
  useEffect(() => {
    if (!owner || !addresses || restriction !== "no_postomat") return;
    const abort = new AbortController();
    const cities = new Set(addresses.filter(a => a.method === "nova_poshta").map(a => a.settlementRef));
    void Promise.all([...cities].map(async city => {
      const result = await getWarehouses(city, abort.signal).catch(() => null);
      const refs = new Set(result?.data?.filter(w => w.type?.toLowerCase() === "branch").map(w => w.ref));
      return addresses.filter(a => a.settlementRef === city && a.warehouseRef && refs.has(a.warehouseRef)).map(a => a.id);
    })).then(ids => {
      if (!abort.signal.aborted) setVerified({ list: addresses, ids: new Set(ids.flat()) });
    });
    return () => abort.abort();
  }, [owner, addresses, restriction]);

  const choices = !owner || restriction === "pickup_only" ? [] : (addresses ?? []).filter(a =>
    restriction !== "no_postomat" || a.method !== "nova_poshta" || (verified?.list === addresses && verified.ids.has(a.id)));
  const chosenId = choices.some(a => a.id === chosen) ? chosen : "new";

  function choose(id: string) {
    interacted.current = true;
    setChosen(id);
    apply(addresses?.find((a) => a.id === id) ?? null);
  }

  function release() {
    interacted.current = true;
    if (chosen !== "new") setChosen("new");
  }

  async function saveAfterOrder(form: FormData, delivery: CreateOrderRequest["delivery"]) {
    if (!owner || !delivery || form.get("saveAddress") !== "on" || delivery.method === "pickup") return;
    try {
      await withAccountCsrf(
        (h) => postAddress(h, {
          label: null,
          method: delivery.method,
          settlementRef: delivery.settlementRef,
          warehouseRef: delivery.warehouseRef,
          address: delivery.address ?? null,
          isDefault: !addresses?.length,
        }, true),
        owner,
      );
    } catch {}
  }

  return {
    signedIn: owner !== null,
    addresses: choices,
    chosen: chosenId,
    choose,
    release,
    canSave: owner !== null && chosenId === "new" && (addresses?.length ?? 0) < ADDRESS_LIMIT,
    saveAfterOrder,
  };
}
