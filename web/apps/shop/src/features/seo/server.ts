import "server-only";
import { notFound, permanentRedirect } from "next/navigation";
import { cacheLife, cacheTag } from "next/cache";
import { api } from "@polivalko/shared/api/server";
import { safeInternalPath } from "@polivalko/shared/lib/safe-url";
import { loaded } from "@/shared/lib/api-result";

export async function resolveRedirect(path: string) {
  "use cache";
  cacheLife("minutes");
  cacheTag("redirects");
  return loaded(await api.GET("/api/v1/redirects/resolve", { params: { query: { path } } }), "перенаправлення")?.to ?? null;
}

export async function redirectMissingPath(path: string, query?: URLSearchParams): Promise<never> {
  const exact = query?.size ? await resolveRedirect(`${path}?${query}`) : null;
  const target = safeInternalPath(exact ?? await resolveRedirect(path));
  if (target) permanentRedirect(target);
  notFound();
}
