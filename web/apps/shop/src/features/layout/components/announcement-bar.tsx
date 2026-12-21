import { cookies } from "next/headers";
import { connection } from "next/server";
import { getAnnouncements } from "@/features/content/server";
import { AnnouncementBarClient, type AnnouncementSlide } from "./announcement-bar-client";

const DISMISS_COOKIE = "pv_announce_dismissed";

const shortDateFmt = new Intl.DateTimeFormat("uk-UA", {
  day: "numeric",
  month: "short",
  timeZone: "Europe/Kyiv",
});

function formatEndsAt(endsAt: string | null | undefined): string | null {
  if (!endsAt) return null;
  const parsed = new Date(endsAt);
  if (Number.isNaN(parsed.getTime())) return null;
  return `до ${shortDateFmt.format(parsed)}`;
}

function hashToken(input: string): string {
  let hash = 2166136261;
  for (let i = 0; i < input.length; i += 1) {
    hash ^= input.charCodeAt(i);
    hash = Math.imul(hash, 16777619);
  }
  return (hash >>> 0).toString(36);
}

function normalizeTheme(raw: string | null | undefined): AnnouncementSlide["theme"] {
  const value = raw?.trim().toLowerCase();
  return value === "dark" || value === "season" || value === "urgent" ? value : "promo";
}

function parseDismissed(raw: string | undefined): string[] {
  if (!raw) return [];
  return raw
    .split(",")
    .map((part) => part.trim())
    .filter(Boolean)
    .slice(-20);
}

export async function AnnouncementBar() {
  await connection();
  const data = await getAnnouncements().catch(() => null);
  if (!data || data.items.length === 0) return null;

  const allSlides: AnnouncementSlide[] = data.items.map((item) => {
    const theme = normalizeTheme(item.theme);
    const badge = item.badge?.trim() || null;
    return {
      token: hashToken(`${theme}|${badge ?? ""}|${item.text}`),
      text: item.text,
      link: item.link?.trim() || null,
      theme,
      badge,
      buttonLabel: item.buttonLabel?.trim() || null,
      endsAtLabel: formatEndsAt(item.endsAt),
      dismissible: item.dismissible ?? true,
    };
  });

  const cookieStore = await cookies();
  const dismissedList = parseDismissed(cookieStore.get(DISMISS_COOKIE)?.value);
  const dismissedSet = new Set(dismissedList);
  const visibleSlides = allSlides.filter((s) => !s.dismissible || !dismissedSet.has(s.token));

  if (visibleSlides.length === 0) return null;

  return (
    <AnnouncementBarClient
      slides={visibleSlides}
      initialDismissed={dismissedList}
      intervalSeconds={data.intervalSeconds}
      dismissCookie={DISMISS_COOKIE}
    />
  );
}
