import { ActionIcon, Badge, Button, Checkbox, CloseButton, Group, Text, TextInput } from '@mantine/core'
import { IconChevronDown, IconChevronRight, IconSearch, IconX } from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import type { ConsoleCategory } from '../api/catalogApi'
import type { PromotionCategoryRule } from '../api/promotionsApi'
import { descendantIds, orderCategories } from '../lib/categoryTree'

type Props = {
  categories: ConsoleCategory[]
  value: PromotionCategoryRule[]
  onChange: (next: PromotionCategoryRule[]) => void
  label?: string
  disabled?: boolean
  maxHeight?: number
}

/**
 * Expands PromotionCategoryRule[] (which may contain includeSubcategories: true)
 * into the exact set of selected category IDs.
 */
function expandRulesToSet(categories: ConsoleCategory[], rules: PromotionCategoryRule[]): Set<string> {
  const set = new Set<string>()
  for (const rule of rules) {
    if (rule.includeSubcategories) {
      for (const id of descendantIds(categories, rule.categoryId)) {
        set.add(id)
      }
    } else {
      set.add(rule.categoryId)
    }
  }
  return set
}

/**
 * Converts a Set of exact selected category IDs back to PromotionCategoryRule[].
 * Uses includeSubcategories: false so every checked/unchecked subgroup is preserved exactly.
 */
function setToRules(ids: Set<string>): PromotionCategoryRule[] {
  return Array.from(ids).map((categoryId) => ({
    categoryId,
    includeSubcategories: false,
  }))
}

export function CategoryTreePicker({
  categories,
  value,
  onChange,
  label = 'Групи та підгрупи товарів',
  disabled = false,
  maxHeight = 220,
}: Props) {
  const [search, setSearch] = useState('')
  const [expanded, setExpanded] = useState<Set<string>>(() => new Set())

  const ordered = useMemo(() => orderCategories(categories), [categories])

  const { childrenByParent, parentById, byId } = useMemo(() => {
    const map = new Map<string, string[]>()
    const pMap = new Map<string, string | null>()
    const idMap = new Map<string, ConsoleCategory>()
    const allIds = new Set(categories.map((c) => c.id))
    for (const c of categories) {
      idMap.set(c.id, c)
      const pid = c.parentId && allIds.has(c.parentId) ? c.parentId : null
      pMap.set(c.id, pid)
      if (pid) {
        const list = map.get(pid) ?? []
        list.push(c.id)
        map.set(pid, list)
      }
    }
    return { childrenByParent: map, parentById: pMap, byId: idMap }
  }, [categories])

  const selectedSet = useMemo(() => expandRulesToSet(categories, value), [categories, value])

  const trimmedQuery = search.trim().toLowerCase()

  const visibleRows = useMemo(() => {
    if (trimmedQuery) {
      const matched = new Set<string>()
      for (const c of ordered) {
        if (c.name.toLowerCase().includes(trimmedQuery) || (c.slug && c.slug.toLowerCase().includes(trimmedQuery))) {
          matched.add(c.id)
          // Include ancestors so hierarchy stays clear
          let cur = parentById.get(c.id) ?? null
          while (cur) {
            matched.add(cur)
            cur = parentById.get(cur) ?? null
          }
          // Include direct descendants of a matched group
          for (const d of descendantIds(categories, c.id)) {
            matched.add(d)
          }
        }
      }
      return ordered.filter((c) => matched.has(c.id))
    }

    // Normal tree mode: show roots + rows whose ancestors are all expanded
    return ordered.filter((c) => {
      let cur = parentById.get(c.id) ?? null
      while (cur) {
        if (!expanded.has(cur)) return false
        cur = parentById.get(cur) ?? null
      }
      return true
    })
  }, [ordered, trimmedQuery, parentById, expanded, categories])

  function toggleExpand(id: string) {
    setExpanded((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }

  function toggleNode(id: string) {
    if (disabled) return
    const desc = descendantIds(categories, id)
    const hasChildren = (childrenByParent.get(id)?.length ?? 0) > 0
    const allSelected = Array.from(desc).every((d) => selectedSet.has(d))

    const next = new Set(selectedSet)
    if (allSelected) {
      for (const d of desc) next.delete(d)
    } else {
      for (const d of desc) next.add(d)
      // Auto-expand parent group when selected so user immediately sees and can uncheck subgroups
      if (hasChildren) {
        setExpanded((prev) => {
          const e = new Set(prev)
          e.add(id)
          return e
        })
      }
    }
    onChange(setToRules(next))
  }

  function removeOne(id: string) {
    if (disabled) return
    const next = new Set(selectedSet)
    next.delete(id)
    onChange(setToRules(next))
  }

  const selectedArray = useMemo(() => Array.from(selectedSet), [selectedSet])

  return (
    <div className="cat-tree-picker">
      <div className="cat-tree-header">
        <Group gap={6} wrap="nowrap">
          <Text size="xs" fw={650}>{label}</Text>
          {selectedSet.size > 0 ? (
            <Badge size="xs" variant="filled" color="dark">
              {selectedSet.size}
            </Badge>
          ) : null}
        </Group>
        <Group gap={6} wrap="nowrap" style={{ flex: '1 1 180px', justifyContent: 'flex-end' }}>
          <TextInput
            size="xs"
            radius="xl"
            aria-label="Пошук групи або підгрупи"
            placeholder="Пошук"
            leftSection={<IconSearch size={13} />}
            rightSection={search ? <CloseButton size="xs" onClick={() => setSearch('')} /> : null}
            value={search}
            onChange={(e) => setSearch(e.currentTarget.value)}
            style={{ flex: '1 1 160px', maxWidth: 260 }}
          />
          {selectedSet.size > 0 && !disabled ? (
            <Button size="compact-xs" variant="subtle" color="gray" onClick={() => onChange([])}>
              Очистити
            </Button>
          ) : null}
        </Group>
      </div>

      <div className="cat-tree-scroll" style={{ maxHeight }}>
        {visibleRows.length === 0 ? (
          <div className="cat-tree-empty">Категорій не знайдено</div>
        ) : (
          <table className="cat-tree-table">
            <tbody>
              {visibleRows.map((cat) => {
                const children = childrenByParent.get(cat.id) ?? []
                const hasChildren = children.length > 0
                const isExpanded = Boolean(trimmedQuery) || expanded.has(cat.id)
                const desc = hasChildren ? descendantIds(categories, cat.id) : null
                const checkedCount = desc ? Array.from(desc).filter((d) => selectedSet.has(d)).length : 0
                const isChecked = hasChildren
                  ? checkedCount === (desc?.size ?? 0)
                  : selectedSet.has(cat.id)
                const isIndeterminate = hasChildren && checkedCount > 0 && checkedCount < (desc?.size ?? 0)

                return (
                  <tr
                    key={cat.id}
                    className="cat-tree-row"
                    data-selected={selectedSet.has(cat.id) ? 'true' : undefined}
                  >
                    <td className="cat-tree-cell" style={{ paddingLeft: 8 + cat.depth * 20 }}>
                      <div className="cat-tree-cell-inner">
                        {hasChildren ? (
                          <button
                            type="button"
                            className="cat-tree-expander"
                            aria-label={isExpanded ? 'Згорнути підгрупи' : 'Розгорнути підгрупи'}
                            onClick={() => toggleExpand(cat.id)}
                          >
                            {isExpanded ? <IconChevronDown size={14} /> : <IconChevronRight size={14} />}
                          </button>
                        ) : (
                          <span className="cat-tree-expander-spacer" />
                        )}
                        <Checkbox
                          size="xs"
                          disabled={disabled}
                          checked={isChecked}
                          indeterminate={isIndeterminate}
                          onChange={() => toggleNode(cat.id)}
                          label={
                            <span className="cat-tree-label">
                              <span className={cat.depth === 0 ? 'cat-tree-name is-root' : 'cat-tree-name'}>
                                {cat.name}
                              </span>
                              {hasChildren ? (
                                <span className="cat-tree-subcount">
                                  ({children.length} підгр.)
                                </span>
                              ) : null}
                            </span>
                          }
                        />
                      </div>
                    </td>
                    <td className="cat-tree-count">
                      {typeof cat.productCount === 'number' ? cat.productCount : ''}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        )}
      </div>

      {selectedArray.length > 0 ? (
        <div className="promo-chip-list">
          {selectedArray.slice(0, 10).map((id) => (
            <span key={id} className="promo-scope-chip">
              <span className="promo-scope-chip-name">{byId.get(id)?.name ?? id}</span>
              {!disabled ? (
                <ActionIcon size={22} variant="subtle" color="gray" onClick={() => removeOne(id)} aria-label={`Прибрати ${byId.get(id)?.name ?? id}`}>
                  <IconX size={12} />
                </ActionIcon>
              ) : null}
            </span>
          ))}
          {selectedArray.length > 10 ? (
            <Badge size="xs" variant="light" color="gray">
              + ще {selectedArray.length - 10}
            </Badge>
          ) : null}
        </div>
      ) : null}
    </div>
  )
}
