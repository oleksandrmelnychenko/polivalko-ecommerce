import { scoreRecord, searchRecords, ukCompare, type SearchField } from '@polivalko/shared/lib/searchEngine'
import type { AttributeDefinition, AttributeFilterView, AttributeKind } from '../api/dictionariesApi'

export const ATTRIBUTE_KIND_OPTIONS: { value: AttributeKind; label: string }[] = [
  { value: 'list', label: 'Список' },
  { value: 'number', label: 'Число' },
  { value: 'boolean', label: 'Так / ні' },
]

export const FILTER_VIEW_OPTIONS: { value: AttributeFilterView; label: string }[] = [
  { value: 'checkboxes', label: 'Прапорці' },
  { value: 'range', label: 'Діапазон' },
]

export const ATTRIBUTE_KIND_LABELS: Record<AttributeKind, string> = { list: 'Список', number: 'Число', boolean: 'Так / ні' }
export const FILTER_VIEW_LABELS: Record<AttributeFilterView, string> = { checkboxes: 'Прапорці', range: 'Діапазон' }

const ATTRIBUTE_SEARCH_FIELDS: readonly SearchField<AttributeDefinition>[] = [
  { name: 'name', weight: 10, value: (attr) => attr.name },
  { name: 'aliases', weight: 8, value: (attr) => attr.aliases },
  { name: 'unit', weight: 5, value: (attr) => attr.unit },
  { name: 'kind', weight: 4, value: (attr) => [attr.kind, ATTRIBUTE_KIND_LABELS[attr.kind], FILTER_VIEW_LABELS[attr.filterView]] },
]

export function sortAttributes(list: readonly AttributeDefinition[]): AttributeDefinition[] {
  return [...list].sort((a, b) => a.sortOrder - b.sortOrder || ukCompare(a.name, b.name))
}

export function searchAttributes(list: readonly AttributeDefinition[], term: string): AttributeDefinition[] {
  if (!term.trim()) return [...list]
  return searchRecords(list, term, { fields: ATTRIBUTE_SEARCH_FIELDS }).map((hit) => hit.item)
}

export function matchesAttribute(attribute: AttributeDefinition, term: string): boolean {
  if (!term.trim()) return true
  return scoreRecord(attribute, term, ATTRIBUTE_SEARCH_FIELDS) !== null
}
