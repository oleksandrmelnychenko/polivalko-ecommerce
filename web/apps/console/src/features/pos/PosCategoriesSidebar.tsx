import { ActionIcon, Skeleton, Text, TextInput } from '@mantine/core'
import { IconCategory, IconChevronDown, IconChevronRight, IconLayoutGrid, IconSearch, IconX } from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import type { PosCategory } from './posApi'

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

export function PosCategoriesSidebar({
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

  const ancestorIds = useMemo(() => {
    const map = new Map<string, string | null>()
    for (const c of categories) map.set(c.id, c.parentId)
    const set = new Set<string>()
    let cur = selectedCategoryId
    let guard = 0
    while (cur && guard < 16) {
      const parent = map.get(cur) ?? null
      if (parent) set.add(parent)
      cur = parent
      guard++
    }
    return set
  }, [categories, selectedCategoryId])

  const normalizedFilter = filterTerm.trim().toLowerCase()
  const filteredFlat = useMemo(() => {
    if (!normalizedFilter) return null
    return categories.filter((c) => c.name.toLowerCase().includes(normalizedFilter))
  }, [categories, normalizedFilter])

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
        <div className="pos-cat-row" data-active={isSelected || undefined}>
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
              {isExpanded ? <IconChevronDown size={14} /> : <IconChevronRight size={14} />}
            </button>
          ) : (
            <span className="pos-cat-dot" aria-hidden="true" />
          )}
          <button
            type="button"
            className="pos-cat-btn"
            aria-pressed={isSelected}
            onClick={() => handleSelectNode(node)}
          >
            <span className="pos-cat-name">{node.name}</span>
            <span className="pos-cat-count">{node.totalProductCount}</span>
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
          placeholder="Фільтр категорій…"
          leftSection={<IconSearch size={13} />}
          rightSection={
            filterTerm ? (
              <ActionIcon size="xs" variant="subtle" color="gray" aria-label="Очистити фільтр категорій" onClick={() => setFilterTerm('')}>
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
        ) : filteredFlat ? (
          filteredFlat.length === 0 ? (
            <Text size="xs" c="dimmed" p="xs">
              Категорій не знайдено.
            </Text>
          ) : (
            filteredFlat.map((cat) => (
              <div key={cat.id} className="pos-cat-row" data-active={selectedCategoryId === cat.id || undefined}>
                <span className="pos-cat-dot" aria-hidden="true" />
                <button
                  type="button"
                  className="pos-cat-btn"
                  aria-pressed={selectedCategoryId === cat.id}
                  onClick={() => onSelectCategory(cat.id)}
                >
                  <span className="pos-cat-name">{cat.name}</span>
                  <span className="pos-cat-count">{cat.totalProductCount}</span>
                </button>
              </div>
            ))
          )
        ) : (
          <>
            <div className="pos-cat-row pos-cat-all" data-active={selectedCategoryId === null || undefined}>
              <IconLayoutGrid size={15} className="pos-cat-all-icon" />
              <button
                type="button"
                className="pos-cat-btn"
                aria-pressed={selectedCategoryId === null}
                onClick={() => onSelectCategory(null)}
              >
                <span className="pos-cat-name">Усі товари</span>
                <span className="pos-cat-count">{totalProducts}</span>
              </button>
            </div>

            {tree.map((node) => renderNode(node, 0))}
          </>
        )}
      </div>
    </aside>
  )
}
