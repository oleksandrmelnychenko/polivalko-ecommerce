import type { CatalogFilePreview } from '../api/catalogApi'

type ImportRow = CatalogFilePreview['rows'][number]
export type Corrections = Record<number, { skip: boolean; values: Record<string, string> }>
export type OriginalRows = Record<number, ImportRow>

// Later previews contain the corrected values. Keep the first preview only for edited lines.
export function rememberOriginals(rows: ImportRow[], edits: Corrections, previous: OriginalRows): OriginalRows {
  const originals: OriginalRows = {}
  for (const row of rows) {
    if (edits[row.line]) originals[row.line] = previous[row.line] ?? row
  }
  return originals
}

export function restoreImportRow(rows: ImportRow[], index: number, originals: OriginalRows, draft: Corrections) {
  const line = rows[index].line
  const next = { ...draft }
  delete next[line]
  const original = originals[line]
  return {
    draft: next,
    rows: original ? rows.map(row => row.line === line ? original : row) : rows,
  }
}
