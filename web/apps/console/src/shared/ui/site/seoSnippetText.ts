const LEADING_HEADING_RE = /^\s*<h[1-6]\b[^>]*>[\s\S]*?<\/h[1-6]\s*>\s*/i
const SENTENCE_BLOCK_END_RE = /<\/(?:h[1-6]|p)\s*>/gi
const TAG_RE = /<[^>]*>/g
const TERMINAL_PUNCT_RE = /[.!?:;…]$/
const TRAILING_PUNCT_RE = /[\s.,;:–—\-/(«"]+$/

export const SNIPPET_MIN_SENTENCE_LENGTH = 120

function decodeEntities(text: string): string {
  return text
    .replace(/&nbsp;/gi, ' ')
    .replace(/&quot;/gi, '"')
    .replace(/&#39;|&apos;/gi, "'")
    .replace(/&lt;/gi, '<')
    .replace(/&gt;/gi, '>')
    .replace(/&amp;/gi, '&')
}

function htmlToPlainBlocks(html: string): string {
  const separated = html.replace(SENTENCE_BLOCK_END_RE, '\n')
  const decoded = decodeEntities(separated.replace(TAG_RE, ' '))
  let out = ''
  for (const rawPart of decoded.split('\n')) {
    const part = rawPart.replace(/\s+/g, ' ').trim()
    if (!part) continue
    if (out) {
      out += TERMINAL_PUNCT_RE.test(out) ? ` ${part}` : `. ${part}`
    } else {
      out = part
    }
  }
  return out
}

/**
 * Extracts readable plain text from product/content HTML for search snippet previews,
 * matching backend SeoTemplates.DescriptionSnippet: drops a redundant leading heading when
 * enough body text follows, and separates unpunctuated headings/paragraphs with a period.
 */
export function htmlToSnippetText(html: string): string {
  if (!html || !html.trim()) return ''
  const withoutHeading = html.replace(LEADING_HEADING_RE, '')
  if (withoutHeading.length < html.length) {
    const body = htmlToPlainBlocks(withoutHeading)
    if (body.length >= SNIPPET_MIN_SENTENCE_LENGTH) return body
  }
  return htmlToPlainBlocks(html)
}

/**
 * Clips a search title or description cleanly within `limit` characters: prefers a full sentence
 * end for descriptions and otherwise cuts at a word boundary with an ellipsis.
 */
export function clipSnippet(
  text: string,
  limit: number,
  options?: { preferSentence?: boolean; minSentenceLength?: number },
): string {
  const clean = text.replace(/\s+/g, ' ').trim()
  if (clean.length <= limit) return clean

  if (options?.preferSentence) {
    const minSentence = options.minSentenceLength ?? SNIPPET_MIN_SENTENCE_LENGTH
    const head = clean.slice(0, limit)
    const sentenceEnd = Math.max(head.lastIndexOf('.'), head.lastIndexOf('!'), head.lastIndexOf('?'))
    if (sentenceEnd >= minSentence - 1) {
      return head.slice(0, sentenceEnd + 1)
    }
  }

  const head = clean.slice(0, limit - 1)
  const lastSpace = head.lastIndexOf(' ')
  const cut = lastSpace > Math.floor(limit * 0.55) ? head.slice(0, lastSpace) : head
  return `${cut.replace(TRAILING_PUNCT_RE, '')}…`
}
