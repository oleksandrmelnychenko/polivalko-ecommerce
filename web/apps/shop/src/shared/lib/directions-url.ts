import { safeHttpUrl } from "@polivalko/shared/lib/safe-url";

export function directionsUrl(mapUrl?: string | null, address?: string | null) {
  const safeMap = safeHttpUrl(mapUrl);
  if (safeMap) return safeMap;
  const destination = address?.trim();
  if (!destination) return null;
  return "https://www.google.com/maps/dir/?" + new URLSearchParams({ api: "1", destination });
}
