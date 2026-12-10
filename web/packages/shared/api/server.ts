import "server-only";
import createClient from "openapi-fetch";
import { apiInternalUrl } from "./origin";
import type { paths } from "./schema";

export const api = createClient<paths>({
  baseUrl: apiInternalUrl,
});

api.use({
  onRequest({ request }) {
    if (!request.signal && typeof AbortSignal !== "undefined" && "timeout" in AbortSignal) {
      return new Request(request, { signal: AbortSignal.timeout(10_000) });
    }
    return request;
  },
});
