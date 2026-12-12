import type { Contacts } from "@polivalko/shared/api/types";
import { safeExternalUrl } from "@polivalko/shared/lib/safe-url";

export type SocialLink = { name: string; url: string; placeholder?: boolean };

export function isRealSocialProfile(url: string): boolean {
  const safe = safeExternalUrl(url, ["viber:"]);
  if (!safe) return false;
  if (!/^https?:/i.test(safe)) return true;
  const parsed = new URL(safe);
  return parsed.pathname.replace(/\/+$/, "").length > 0 || Boolean(parsed.search || parsed.hash);
}

export function socialLinks(contacts: Contacts | null | undefined): SocialLink[] {
  const entries: { name: string; raw: string | null | undefined; extraSchemes?: readonly string[] }[] = [
    { name: contacts?.instagram?.replace(/\/$/, "") === "https://www.instagram.com/poli_valko" ? "Instagram · @poli_valko" : "Instagram", raw: contacts?.instagram },
    { name: "Facebook", raw: contacts?.facebook },
    { name: "Telegram", raw: contacts?.telegram },
    { name: "Viber", raw: contacts?.viber, extraSchemes: ["viber:"] },
    { name: "YouTube", raw: contacts?.youTube },
  ];
  const result: SocialLink[] = [];
  for (const entry of entries) {
    const safe = safeExternalUrl(entry.raw, entry.extraSchemes);
    if (!safe) continue;
    result.push({
      name: entry.name,
      url: safe,
      placeholder: /^https?:\/\/example\.com(?:\/|$)/i.test(safe),
    });
  }
  return result;
}

export function activeSocialLinks(contacts: Contacts | null | undefined): SocialLink[] {
  return socialLinks(contacts).filter((item) => !item.placeholder && isRealSocialProfile(item.url));
}
