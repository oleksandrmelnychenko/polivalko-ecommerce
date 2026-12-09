import { ActionIcon, Skeleton, Text, TextInput } from '@mantine/core'
import { searchCategoryTree } from '@polivalko/shared/lib/searchEngine'
import { categoryIcon } from '@polivalko/shared/ui/category-icon'
import { IconCategory, IconCheck, IconChevronDown, IconChevronRight, IconLayoutGrid, IconSearch, IconX } from '@tabler/icons-react'
import { createElement, memo, useMemo, useState } from 'react'
import type { PosCategory } from './posApi'

const countFormat = new Intl.NumberFormat('uk-UA')

function PosCategoryMark({ category }: { category: PosCategory }) {
  return (
    <span className="pos-cat-mark" aria-hidden="true">
      {createElement(categoryIcon(category.name, true), { size: 16, stroke: 1.7, 'aria-hidden': true })}
    </span>
  )
}

type PosCategoriesSidebarProps = {
  categories: PosCategory[]
  loading: boolean
  selectedCategoryId: string | null
  onSelectCategory: (categoryId: string | null) => void
}

type CategoryNode = PosCategory & {
  children: CategoryNode[]
}

function buildCategoryTree(categories: PosCategory[]): CategoryNode[] {
  const byId = new Map<string, CategoryNode>()
  for (const cat of categories) {
    byId.set(cat.id, { ...cat, children: [] })
  }
  const roots: CategoryNode[] = []
  for (const node of byId.values()) {
    if (node.parentId && byId.has(node.parentId)) {
      byId.get(node.parentId)!.children.push(node)
    } else {
      roots.push(node)
    }
  }
  return roots
}

export const PosCategoriesSidebar = memo(function PosCategoriesSidebar({
  categories,
  loading,
  selectedCategoryId,
  onSelectCategory,
}: PosCategoriesSidebarProps) {
  const [filterTerm, setFilterTerm] = useState('')
  const [expanded, setExpanded] = useState<Record<string, boolean>>({})

  const tree = useMemo(() => buildCategoryTree(categories), [categories])

  const totalProducts = useMemo(
    () => tree.reduce((sum, node) => sum + node.totalProductCount, 0),
    [tree],
  )

  const parentById = useMemo(() => {
    const map = new Map<string, string | null>()
    for (const c of categories) map.set(c.id, c.parentId)
    return map
  }, [categories])

  const ancestorIds = useMemo(() => {
    const set = new Set<string>()
    let cur = selectedCategoryId
    let guard = 0
    while (cur && guard < 16) {
      const parent = parentById.get(cur) ?? null
      if (parent) set.add(parent)
      cur = parent
      guard++
    }
    return set
  }, [parentById, selectedCategoryId])

  const trimmedFilter = filterTerm.trim()
  const filteredMatches = useMemo(() => {
    if (!trimmedFilter) return null
    return searchCategoryTree(categories, trimmedFilter).matches
  }, [categories, trimmedFilter])

  const toggleExpand = (id: string) => {
    setExpanded((prev) => ({ ...prev, [id]: !prev[id] }))
  }

  const handleSelectNode = (node: CategoryNode) => {
    onSelectCategory(node.id)
    if (node.children.length > 0) {
      setExpanded((prev) => ({ ...prev, [node.id]: true }))
    }
  }

  const renderNode = (node: CategoryNode, depth: number) => {
    const hasChildren = node.children.length > 0
    const isSelected = selectedCategoryId === node.id
    const isExpanded = Boolean(expanded[node.id] || ancestorIds.has(node.id) || (isSelected && hasChildren))

    return (
      <div key={node.id} className="pos-cat-branch" data-depth={depth}>
        <div
          className="pos-cat-row"
          data-active={isSelected || undefined}
          style={depth > 0 ? { paddingInlineStart: 10 + Math.min(depth, 4) * 16 } : undefined}
        >
          {depth > 0 ? <span className="pos-cat-tree-line" aria-hidden="true" /> : null}
          {hasChildren ? (
            <button
              type="button"
              className="pos-cat-chevron"
              aria-label={isExpanded ? `Згорнути ${node.name}` : `Розгорнути ${node.name}`}
              onClick={(e) => {
                e.stopPropagation()
                toggleExpand(node.id)
              }}
            >
              {isExpanded ? <IconChevronDown size={13} /> : <IconChevronRight size={13} />}
            </button>
          ) : null}
          <button
            type="button"
            className="pos-cat-btn"
            aria-pressed={isSelected}
            onClick={() => handleSelectNode(node)}
          >
            {depth > 0 ? <PosCategoryMark category={node} /> : null}
            <span className="pos-cat-name">{node.name}</span>
            {isSelected ? <IconCheck size={14} stroke={2} className="pos-cat-check" aria-hidden="true" /> : null}
            <span className="pos-cat-count">{countFormat.format(node.totalProductCount)}</span>
          </button>
        </div>

        {hasChildren && isExpanded ? (
          <div className="pos-cat-children">
            {node.children.map((child) => renderNode(child, depth + 1))}
          </div>
        ) : null}
      </div>
    )
  }

  return (
    <aside className="pos-cat-sidebar" aria-label="Категорії товарів">
      <div className="pos-cat-header">
        <span className="pos-cat-title">
          <IconCategory size={16} />
          Категорії
        </span>
        {selectedCategoryId ? (
          <button
            type="button"
            className="pos-cat-reset"
            onClick={() => onSelectCategory(null)}
          >
            Усі
          </button>
        ) : null}
      </div>

      {categories.length > 8 ? (
        <TextInput
          size="xs"
          placeholder="Пошук категорії…"
          leftSection={<IconSearch size={13} />}
          rightSection={
            filterTerm ? (
              <ActionIcon size="xs" variant="subtle" color="gray" aria-label="Очистити пошук" onClick={() => setFilterTerm('')}>
                <IconX size={12} />
              </ActionIcon>
            ) : null
          }
          value={filterTerm}
          onChange={(e) => setFilterTerm(e.currentTarget.value)}
          className="pos-cat-search"
        />
      ) : null}

      <div className="pos-cat-scroll">
        {loading && categories.length === 0 ? (
          <div className="pos-cat-skeletons">
            {Array.from({ length: 8 }).map((_, i) => (
              <Skeleton key={i} height={32} radius="md" />
            ))}
          </div>
        ) : filteredMatches ? (
          filteredMatches.length === 0 ? (
            <Text size="xs" c="dimmed" p="xs">
              Категорій не знайдено.
            </Text>
          ) : (
            filteredMatches.map(({ item: cat, breadcrumb }) => {
              const isSelected = selectedCategoryId === cat.id
              return (
                <div key={cat.id} className="pos-cat-row" data-active={isSelected || undefined}>
                  <button
                    type="button"
                    className="pos-cat-btn"
                    aria-pressed={isSelected}
                    title={breadcrumb ? `${breadcrumb} / ${cat.name}` : cat.name}
                    onClick={() => onSelectCategory(cat.id)}
                  >
                    {cat.parentId ? <PosCategoryMark category={cat} /> : null}
                    <span className="pos-cat-name">
                      <span>{cat.name}</span>
                      {breadcrumb ? (
                        <span style={{ display: 'block', fontSize: 11, opacity: 0.68, fontWeight: 400 }}>
                          {breadcrumb}
                        </span>
                      ) : null}
                    </span>
                    {isSelected ? <IconCheck size={14} stroke={2} className="pos-cat-check" aria-hidden="true" /> : null}
                    <span className="pos-cat-count">{countFormat.format(cat.totalProductCount)}</span>
                  </button>
                </div>
              )
            })
          )
        ) : (
          <>
            <div className="pos-cat-row pos-cat-all" data-active={selectedCategoryId === null || undefined}>
              <button
                type="button"
                className="pos-cat-btn"
                aria-pressed={selectedCategoryId === null}
                onClick={() => onSelectCategory(null)}
              >
                <span className="pos-cat-mark" aria-hidden="true">
                  <IconLayoutGrid size={16} stroke={1.7} aria-hidden="true" />
                </span>
                <span className="pos-cat-name">Усі товари</span>
                {selectedCategoryId === null ? <IconCheck size={14} stroke={2} className="pos-cat-check" aria-hidden="true" /> : null}
                <span className="pos-cat-count">{countFormat.format(totalProducts)}</span>
              </button>
            </div>

            {tree.map((node) => renderNode(node, 0))}
          </>
        )}
      </div>
    </aside>
  )
})
