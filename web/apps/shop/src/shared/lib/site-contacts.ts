import "server-only";
import { cacheLife, cacheTag } from "next/cache";
import { api } from "@polivalko/shared/api/server";
import { loaded } from "@/shared/lib/api-result";

export async function getContacts() {
  "use cache";
  cacheLife("hours");
  cacheTag("content");
  return loaded(await api.GET("/api/v1/contacts"), "контакти");
}
