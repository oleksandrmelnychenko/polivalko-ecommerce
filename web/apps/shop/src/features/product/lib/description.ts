import type { ProductDetails } from "@polivalko/shared/api/types";
import { plainText } from "@polivalko/shared/lib/format";
import { clip } from "@/shared/lib/clip";

export { clip };

const LEADING_HEADING_RE = /^\s*<h[1-6]\b[^>]*>[\s\S]*?<\/h[1-6]\s*>\s*/i;
const TERMINAL_PUNCT_RE = /[.!?:;…]$/;

function joinBlocksForSnippet(blocks: string[]): string {
  let out = "";
  for (const block of blocks) {
    const clean = block.replace(/\s+/g, " ").trim();
    if (!clean) continue;
    if (out) {
      out += TERMINAL_PUNCT_RE.test(out) ? ` ${clean}` : `. ${clean}`;
    } else {
      out = clean;
    }
  }
  return out;
}

/** The product's own text as one line, short enough for a meta description. */
export function descriptionText(html: string | null | undefined): string {
  if (!html) return "";
  const withoutHeading = html.replace(LEADING_HEADING_RE, "");
  const body = withoutHeading.length < html.length ? joinBlocksForSnippet(plainText(withoutHeading)) : "";
  const text = body.length >= 60 ? body : joinBlocksForSnippet(plainText(html));
  return clip(text, 160);
}

/**
 * The description for structured data: the product's own text in full (search engines read up to 5,000 characters),
 * otherwise the SEO description, which is usually the shop-wide template.
 */
export function markupDescription(product: Pick<ProductDetails, "descriptionHtml" | "seoDescription">): string | undefined {
  return clip(plainText(product.descriptionHtml).join(" "), 5000) || product.seoDescription?.trim() || undefined;
}
