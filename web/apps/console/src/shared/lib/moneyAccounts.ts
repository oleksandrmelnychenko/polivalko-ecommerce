import type { ComboboxItem, ComboboxItemGroup } from '@mantine/core'
import { formatMoney } from '@polivalko/shared/lib/format'

export type SortableMoneyAccount = {
  id: string
  kind: string
  title: string
  organization: string
  currency?: string | null
  balance?: string | null
  isArchived?: boolean
}

export function sortMoneyAccounts<T extends Pick<SortableMoneyAccount, 'kind' | 'title' | 'organization' | 'isArchived'>>(
  list: readonly T[],
): T[] {
  return [...list].sort((a, b) => {
    const aArch = Boolean(a.isArchived)
    const bArch = Boolean(b.isArchived)
    if (aArch !== bArch) return aArch ? 1 : -1
    const kindOrder = (k: string) => (k === 'cash' ? 0 : k === 'bank' ? 1 : 2)
    const ko = kindOrder(a.kind) - kindOrder(b.kind)
    if (ko !== 0) return ko
    const orgCmp = a.organization.localeCompare(b.organization, 'uk')
    if (orgCmp !== 0) return orgCmp
    return a.title.localeCompare(b.title, 'uk')
  })
}

export function groupMoneyAccountOptions<T extends SortableMoneyAccount>(
  list: readonly T[],
  options?: {
    showBalance?: boolean
    showOrg?: boolean
    directCash?: { value: string; label: string }
  },
): ComboboxItemGroup<ComboboxItem>[] {
  const sorted = sortMoneyAccounts(list)
  const formatLabel = (a: T) => {
    const parts = [a.title]
    if (options?.showOrg) parts.push(a.organization)
    if (options?.showBalance && a.balance != null) {
      parts.push(formatMoney({ value: a.balance, currency: a.currency || 'UAH' }))
    }
    return parts.join(' · ')
  }
  const cashItems = sorted.filter((a) => a.kind === 'cash').map((a) => ({ value: a.id, label: formatLabel(a) }))
  const bankItems = sorted.filter((a) => a.kind === 'bank').map((a) => ({ value: a.id, label: formatLabel(a) }))
  const otherItems = sorted
    .filter((a) => a.kind !== 'cash' && a.kind !== 'bank')
    .map((a) => ({ value: a.id, label: formatLabel(a) }))

  const groups: ComboboxItemGroup<ComboboxItem>[] = []
  if (cashItems.length > 0) groups.push({ group: 'Готівкові каси', items: cashItems })
  if (bankItems.length > 0) groups.push({ group: 'Банківські рахунки', items: bankItems })
  if (otherItems.length > 0) groups.push({ group: 'Інші рахунки', items: otherItems })
  if (options?.directCash) groups.push({ group: 'Поза касами', items: [options.directCash] })
  return groups
}
