"use client";

import { useRouter, useSearchParams } from "next/navigation";
import { useEffect, useState } from "react";
import type { OrderStatus } from "@polivalko/shared/api/types";
import { orderStatusLabel } from "@polivalko/shared/lib/labels";
import { ChevronDownIcon, ClipboardIcon, SearchIcon } from "@polivalko/shared/ui/icons";
import { getOrders } from "../api/client";
import { useAccountData } from "../hooks/use-account-data";
import { AccountPager } from "./account-pager";
import { OrderRow } from "./order-row";
import { RowsSkeleton } from "./rows-skeleton";
import { StateBox } from "./state-box";

const ORDER_STATUSES = Object.keys(orderStatusLabel) as OrderStatus[];

function buildOrdersHref(page: number, q: string, status: string) {
  const qs = new URLSearchParams();
  if (q) qs.set("q", q);
  if (status) qs.set("status", status);
  if (page > 1) qs.set("page", String(page));
  const s = qs.toString();
  return s ? `/account/orders?${s}` : "/account/orders";
}

export function OrdersList() {
  const router = useRouter();
  const searchParams = useSearchParams();
  const rawPage = searchParams.get("page");
  const requested = Number(rawPage);
  const page = Number.isSafeInteger(requested) && requested > 0 ? Math.min(requested, 100_000) : 1;

  const urlQuery = (searchParams.get("q") ?? "").trim();
  const rawStatus = (searchParams.get("status") ?? "").trim();
  const status: OrderStatus | "" = ORDER_STATUSES.includes(rawStatus as OrderStatus) ? (rawStatus as OrderStatus) : "";

  const [draftQuery, setDraftQuery] = useState(urlQuery);
  const [trackedUrlQuery, setTrackedUrlQuery] = useState(urlQuery);
  if (urlQuery !== trackedUrlQuery) {
    setTrackedUrlQuery(urlQuery);
    if (urlQuery !== draftQuery.trim()) setDraftQuery(urlQuery);
  }

  useEffect(() => {
    const trimmed = draftQuery.trim();
    if (trimmed === urlQuery) return;
    const timer = setTimeout(() => {
      router.replace(buildOrdersHref(1, trimmed, status), { scroll: false });
    }, 260);
    return () => clearTimeout(timer);
  }, [draftQuery, urlQuery, status, router]);

  const queryKey = `orders-${page}-${urlQuery}-${status}`;
  const { data, loading, failed, reload } = useAccountData(queryKey, (signal) =>
    getOrders(page, { q: urlQuery || undefined, status: status || undefined, signal }),
  );

  const target = data ? Math.min(page, Math.max(1, data.totalPages)) : page;
  const replacePage = rawPage !== null && rawPage !== String(target);
  useEffect(() => {
    if (replacePage) router.replace(buildOrdersHref(target, urlQuery, status), { scroll: false });
  }, [replacePage, router, target, urlQuery, status]);

  const hasFilters = Boolean(urlQuery || status);
  const hrefForPage = (nextPage: number) => buildOrdersHref(nextPage, urlQuery, status);

  function resetFilters() {
    setDraftQuery("");
    router.replace("/account/orders", { scroll: false });
  }

  const showToolbar = hasFilters || (data !== undefined && data.totalItems > 0);

  return (
    <>
      {showToolbar && (
        <div className="orders-tools">
          <label className="orders-search">
            <SearchIcon />
            <input
              type="search"
              aria-label="Пошук замовлень за номером або товаром"
              placeholder="Номер замовлення, товар або артикул…"
              value={draftQuery}
              autoComplete="off"
              onChange={(event) => setDraftQuery(event.target.value)}
            />
          </label>
          <label className="orders-status">
            <select
              aria-label="Статус замовлення"
              value={status}
              onChange={(event) =>
                router.replace(buildOrdersHref(1, draftQuery.trim(), event.target.value), { scroll: false })
              }
            >
              <option value="">Усі статуси</option>
              {ORDER_STATUSES.map((code) => (
                <option key={code} value={code}>
                  {orderStatusLabel[code]}
                </option>
              ))}
            </select>
            <ChevronDownIcon />
          </label>
          {hasFilters && (
            <button type="button" className="orders-reset" onClick={resetFilters}>
              Скинути
            </button>
          )}
        </div>
      )}

      {loading || replacePage ? (
        <RowsSkeleton />
      ) : failed || !data ? (
        <StateBox
          title="Не вдалося завантажити замовлення"
          text="Перевірте зв’язок і спробуйте ще раз."
          action={
            <button type="button" className="btn" onClick={reload}>
              Спробувати ще раз
            </button>
          }
        />
      ) : data.totalItems === 0 ? (
        hasFilters ? (
          <StateBox
            icon={<ClipboardIcon />}
            title="Замовлень за цим запитом не знайдено"
            text="Спробуйте змінити пошуковий запит або обрати інший статус."
            action={
              <button type="button" className="btn btn--quiet" onClick={resetFilters}>
                Скинути фільтри
              </button>
            }
          />
        ) : (
          <StateBox
            icon={<ClipboardIcon />}
            title="Замовлень ще немає"
            text="Після першої покупки тут можна буде перевірити статус замовлення та переглянути чек."
            action={{ href: "/catalog", label: "Перейти до каталогу" }}
          />
        )
      ) : (
        <>
          <table className="order-rows" aria-label="Мої замовлення">
            <thead>
              <tr>
                <th scope="col">Замовлення</th>
                <th scope="col">Статус</th>
                <th scope="col">Оплата</th>
                <th scope="col">Сума</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((order) => (
                <OrderRow key={order.number} order={order} />
              ))}
            </tbody>
          </table>
          <AccountPager page={data.page} totalPages={data.totalPages} href={hrefForPage} />
        </>
      )}
    </>
  );
}
