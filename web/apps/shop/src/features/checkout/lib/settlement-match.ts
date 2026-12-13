import type { Settlement } from "@polivalko/shared/api/types";
import { normalizeSearchText } from "@polivalko/shared/lib/searchEngine";

// A name alone cannot distinguish settlements in different regions.
export function uniqueSettlementMatch(text: string, options: Settlement[]) {
  const name = normalizeSearchText(text);
  if (!name) return;
  let match: Settlement | undefined;
  for (const option of options) {
    if (normalizeSearchText(option.name) !== name) continue;
    if (match) return;
    match = option;
  }
  return match;
}
