const CONTROL_CHAR_RE = /[\u0000-\u001f\u007f]/;

/**
 * Validates that a URL uses http: or https: and carries no embedded userinfo credentials.
 * Returns the normalized URL string, or null when invalid or unsafe.
 */
export function safeHttpUrl(raw: string | null | undefined): string | null {
  const trimmed = raw?.trim();
  if (!trimmed || CONTROL_CHAR_RE.test(trimmed)) return null;
  try {
    const parsed = new URL(trimmed);
    if (parsed.protocol !== "https:" && parsed.protocol !== "http:") return null;
    if (parsed.username || parsed.password) return null;
    return parsed.toString();
  } catch {
    return null;
  }
}

/**
 * Validates an external href URL, allowing http:/https: plus explicitly allowlisted schemes (e.g. "viber:").
 */
export function safeExternalUrl(raw: string | null | undefined, extraSchemes: readonly string[] = []): string | null {
  const http = safeHttpUrl(raw);
  if (http) return http;
  const trimmed = raw?.trim();
  if (!trimmed || CONTROL_CHAR_RE.test(trimmed) || extraSchemes.length === 0) return null;
  try {
    const parsed = new URL(trimmed);
    const allowed = new Set(extraSchemes.map((s) => s.toLowerCase()));
    if (!allowed.has(parsed.protocol.toLowerCase())) return null;
    return parsed.toString();
  } catch {
    return null;
  }
}

/**
 * Validates a relative same-origin path (starts with "/", never "//" or "/\\", no control chars or origin escape).
 */
export function safeInternalPath(raw: string | null | undefined): string | null {
  const trimmed = raw?.trim();
  if (!trimmed || !trimmed.startsWith("/") || trimmed.startsWith("//") || trimmed.startsWith("/\\")) return null;
  if (CONTROL_CHAR_RE.test(trimmed) || trimmed.includes("\\")) return null;
  try {
    const base = "https://polivalko.invalid";
    const resolved = new URL(trimmed, base);
    if (resolved.origin !== base) return null;
    return `${resolved.pathname}${resolved.search}${resolved.hash}`;
  } catch {
    return null;
  }
}

/**
 * Allows either a safe relative path ("/...") or a safe http(s) URL.
 */
export function safeSiteOrHttpUrl(raw: string | null | undefined): string | null {
  return safeInternalPath(raw) ?? safeHttpUrl(raw);
}
