import { ActionIcon, Button, CloseButton, Loader, Menu, SegmentedControl, TextInput, Tooltip } from '@mantine/core'
import { IconArrowDown, IconArrowLeft, IconArrowUp, IconArrowsSort, IconChevronRight, IconRefresh, IconSearch } from '@tabler/icons-react'
import { useEffect, useId, useMemo, useRef, type ReactNode } from 'react'
import { useSearchParams } from 'react-router-dom'
import { searchRecords, ukCollator } from '@polivalko/shared/lib/searchEngine'
import '@/shared/ui/split/split.css'
import './site-home.css'
import './site-records.css'

export type RecordRow = {
  id: string
  name: string
  detail: ReactNode
  icon: ReactNode
  searchText?: string | readonly (string | null | undefined)[]
  filterKey?: string
  sortValues?: Record<string, string | number>
}

export type RecordFilterOption = {
  value: string
  label: string
}

type Props = {
  title: string
  parameter: string
  rows: RecordRow[]
  empty: ReactNode
  loading: boolean
  refreshing: boolean
  refresh: () => void
  searchable?: boolean
  searchPlaceholder?: string
  filterOptions?: readonly RecordFilterOption[]
  filterParam?: string
  sortOptions?: { key: string; label: string; descending?: boolean }[]
  children: (id: string) => ReactNode
}

export function SiteRecordWorkspace({
  title,
  parameter,
  rows,
  empty,
  loading,
  refreshing,
  refresh,
  searchable = true,
  searchPlaceholder = 'Пошук…',
  filterOptions,
  filterParam = 'filter',
  sortOptions,
  children,
}: Props) {
  const [params, setParams] = useSearchParams()
  const prefix = useId()

  const query = params.get('q') ?? ''
  const rawFilter = params.get(filterParam) ?? 'all'
  const activeFilter =
    filterOptions && filterOptions.some((o) => o.value === rawFilter) ? rawFilter : (filterOptions?.[0]?.value ?? 'all')

  const rawSort = params.get('sort') ?? ''
  const sort = useMemo<{ key: string; descending: boolean } | null>(() => {
    if (!sortOptions || !rawSort) return null
    const descending = rawSort.endsWith(':desc')
    const key = rawSort.replace(/:(asc|desc)$/, '')
    return sortOptions.some((o) => o.key === key) ? { key, descending } : null
  }, [rawSort, sortOptions])

  const updateParam = (patch: Record<string, string | null>) => {
    setParams(
      (current) => {
        const next = new URLSearchParams(current)
        for (const [k, v] of Object.entries(patch)) {
          if (!v) next.delete(k)
          else next.set(k, v)
        }
        return next
      },
      { replace: true },
    )
  }

  const ordered = useMemo(() => {
    const afterFilter =
      filterOptions && activeFilter !== 'all'
        ? rows.filter((row) => row.filterKey === activeFilter)
        : rows

    const afterSearch = query.trim()
      ? searchRecords(afterFilter, query, {
          fields: [
            { name: 'name', weight: 9, value: (row) => row.name },
            { name: 'extra', weight: 6, value: (row) => row.searchText },
            { name: 'id', weight: 4, isCode: true, value: (row) => row.id },
          ],
        }).map((hit) => hit.item)
      : afterFilter

    if (!sort) return afterSearch
    return [...afterSearch].sort((a, b) => {
      const x = a.sortValues?.[sort.key] ?? ''
      const y = b.sortValues?.[sort.key] ?? ''
      const xNum = typeof x === 'number' && !Number.isNaN(x)
      const yNum = typeof y === 'number' && !Number.isNaN(y)
      const delta = xNum && yNum ? x - y : ukCollator.compare(String(x), String(y))
      return (sort.descending ? -delta : delta) || ukCollator.compare(a.name, b.name)
    })
  }, [activeFilter, filterOptions, query, rows, sort])

  const picked = params.get(parameter)
  const selected = ordered.find((row) => row.id === picked) ?? ordered[0]
  const editing = Boolean(selected && selected.id === picked)
  const detail = useRef<HTMLDivElement>(null)
  const previous = useRef<string | null>(null)
  useEffect(() => {
    if (!window.matchMedia('(max-width: 52em)').matches) return
    if (editing) detail.current?.focus()
    else if (previous.current) document.getElementById(prefix + previous.current)?.focus()
    previous.current = editing ? picked : null
  }, [editing, picked, prefix])

  function select(id: string | null) {
    updateParam({ [parameter]: id })
  }

  const showControls = !loading && rows.length > 0 && (searchable || (filterOptions && filterOptions.length > 0))
  const isFiltered = Boolean(query.trim() || (filterOptions && activeFilter !== 'all'))

  return (
    <div className="home-workspace site-records" data-editing={editing || undefined}>
      <section className="home-block-list" aria-label={title}>
        <header>
          <h2>{title}</h2>
          <div className="site-record-actions">
            {sortOptions && (
              <Menu position="bottom-end">
                <Menu.Target>
                  <Tooltip label="Сортувати список" openDelay={350}>
                    <ActionIcon
                      variant={sort ? 'light' : 'subtle'}
                      color={sort ? 'brand' : 'gray'}
                      aria-label="Сортувати список"
                    >
                      <IconArrowsSort size={16} />
                    </ActionIcon>
                  </Tooltip>
                </Menu.Target>
                <Menu.Dropdown>
                  {sortOptions.map((option) => (
                    <Menu.Item
                      key={option.key}
                      rightSection={
                        sort?.key === option.key && (sort.descending ? <IconArrowDown size={14} /> : <IconArrowUp size={14} />)
                      }
                      onClick={() => {
                        const nextDesc = sort?.key === option.key ? !sort.descending : Boolean(option.descending)
                        updateParam({ sort: `${option.key}:${nextDesc ? 'desc' : 'asc'}` })
                      }}
                    >
                      {option.label}
                    </Menu.Item>
                  ))}
                  {sort ? (
                    <Menu.Item c="dimmed" onClick={() => updateParam({ sort: null })}>
                      Скинути сортування
                    </Menu.Item>
                  ) : null}
                </Menu.Dropdown>
              </Menu>
            )}
            <Tooltip label="Оновити список" openDelay={350}>
              <ActionIcon variant="subtle" color="gray" loading={refreshing} onClick={refresh} aria-label="Оновити список">
                <IconRefresh size={16} />
              </ActionIcon>
            </Tooltip>
          </div>
        </header>
        {showControls ? (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 8, padding: '8px 12px', borderBottom: '1px solid var(--mantine-color-gray-2)' }}>
            {searchable ? (
              <TextInput
                size="xs"
                aria-label={searchPlaceholder}
                placeholder={searchPlaceholder}
                value={query}
                leftSection={<IconSearch size={14} stroke={1.7} />}
                rightSection={
                  query ? (
                    <CloseButton size="xs" aria-label="Очистити пошук" onClick={() => updateParam({ q: null })} />
                  ) : null
                }
                autoComplete="off"
                spellCheck={false}
                onChange={(event) => updateParam({ q: event.currentTarget.value || null })}
              />
            ) : null}
            {filterOptions && filterOptions.length > 1 ? (
              <SegmentedControl
                size="xs"
                fullWidth
                value={activeFilter}
                data={[...filterOptions]}
                onChange={(val) => updateParam({ [filterParam]: val === 'all' ? null : val })}
              />
            ) : null}
          </div>
        ) : null}
        {loading ? (
          <Loader size="sm" aria-label="Завантаження" />
        ) : !rows.length ? (
          <div className="site-record-empty">{empty}</div>
        ) : !ordered.length ? (
          <div className="site-record-empty">
            За цими умовами нічого не знайдено.
            {isFiltered ? (
              <Button
                size="compact-xs"
                variant="subtle"
                mt={6}
                onClick={() => updateParam({ q: null, [filterParam]: null })}
              >
                Скинути фільтри
              </Button>
            ) : null}
          </div>
        ) : (
          <ol>
            {ordered.map((row) => (
              <li key={row.id}>
                <button
                  type="button"
                  id={prefix + row.id}
                  className="home-block"
                  aria-current={selected?.id === row.id || undefined}
                  onClick={() => select(row.id)}
                >
                  <span className="home-block-icon" aria-hidden="true">
                    {row.icon}
                  </span>
                  <span className="home-block-name">
                    {row.name}
                    <span className="site-record-meta">{row.detail}</span>
                  </span>
                  <IconChevronRight size={14} aria-hidden="true" />
                </button>
              </li>
            ))}
          </ol>
        )}
      </section>
      {selected && (
        <div className="home-block-editor" ref={detail} tabIndex={-1}>
          <Button variant="subtle" color="gray" size="xs" className="home-back" leftSection={<IconArrowLeft size={15} />} onClick={() => select(null)}>
            До списку
          </Button>
          {children(selected.id)}
        </div>
      )}
    </div>
  )
}
