import "server-only";
import createClient from "openapi-fetch";
import { apiInternalUrl } from "./origin";
import type { paths } from "./schema";

export const api = createClient<paths>({
  baseUrl: apiInternalUrl,
  // Request.signal exists even when no signal was supplied. Keep shorter caller deadlines.
  fetch: (request) => fetch(request, {
    signal: AbortSignal.any([request.signal, AbortSignal.timeout(10_000)]),
  }),
});
