import { ActionIcon, Button, Select, TextInput } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { IconCheck, IconChevronLeft, IconChevronRight, IconPhoto, IconPlus, IconSearch, IconX } from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import { sized } from '@polivalko/shared/lib/images'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { Money } from '@/shared/ui/Money'
import { getProducts } from '../api/catalogApi'
import type { CategoryOption } from '../lib/categoryTree'
import { linkItem, maxLinks, maxSources, type LinkItem } from '../lib/productLinks'

export function LinkProduct({ item }: { item: LinkItem }) {
  return <>
    <span className="pl-photo">
      {item.imageUrl ? <img {...sized(item.imageUrl, '40px', 330)} alt="" loading="lazy" /> : <IconPhoto size={18} />}
    </span>
    <span className="pl-caption">
      <span className="pl-name" title={item.name}>{item.name}</span>
      <span className="pl-meta">
        <b>{item.internalCode || item.sku}</b>
        {item.price && <Money value={item.price} />}
        {item.isArchived ? <span>Архів</span> : item.isVisible === false ? <span>Приховано</span>
          : item.availableQuantity !== undefined && <span className={item.availableQuantity <= 0 ? 'pl-none' : undefined}>
            На складі {item.availableQuantity.toLocaleString('uk-UA')}
          </span>}
      </span>
    </span>
  </>
}

type Props = {
  source?: boolean
  title: string
  categories: CategoryOption[]
  initialCategory?: string | null
  selected: LinkItem[]
  onChange: (items: LinkItem[]) => void
  exclude: Set<string>
  existing?: LinkItem[]
  onlyExisting?: boolean
}

export function LinkProductList({ source, title, categories, initialCategory, selected, onChange, exclude, existing, onlyExisting }: Props) {
  const [search, setSearch] = useState('')
  const [term] = useDebouncedValue(search.trim(), 220)
  const [category, setCategory] = useState(initialCategory ?? null)
  const [page, setPage] = useState(1)
  const [local, setLocal] = useState(false)
  const showLocal = local || onlyExisting
  const active = !showLocal && term === search.trim()
  const query = { q: term || undefined, categoryId: category || undefined, page, pageSize: source ? 100 : 30, visible: source ? undefined : true }
  const result = useApiQuery(`product-link-list:${JSON.stringify(query)}`, signal => getProducts(query, signal), { enabled: active })
  const choices = useMemo(() => new Set(selected.map(item => item.id)), [selected])
  const localItems = source ? selected : existing ?? []
  const rows = showLocal ? localItems : active && result.status === 'ready' ? result.data?.items.map(linkItem) ?? [] : []
  const count = showLocal ? rows.length : result.data?.totalItems ?? 0
  const limit = source ? maxSources : maxLinks
  const available = rows.filter(row => !exclude.has(row.id) && !choices.has(row.id))
  const all = rows.length > 0 && rows.every(row => choices.has(row.id) || exclude.has(row.id))
  const busy = !showLocal && (!active || result.isLoading)
  const error = !showLocal && active && (result.status === 'error' || result.status === 'forbidden')

  function toggle(item: LinkItem) {
    if (choices.has(item.id)) onChange(selected.filter(row => row.id !== item.id))
    else if (selected.length < limit && !exclude.has(item.id)) onChange([...selected, item])
  }

  return <section className="pl-panel" aria-label={title}>
    <div className="pl-heading">
      <h2><span>{source ? 1 : 2}</span>{title}</h2>
      {!onlyExisting && <button type="button" className="pl-switch" aria-pressed={local} onClick={() => setLocal(!local)}>
        {local ? 'До каталогу' : `${source ? 'Вибрано' : 'У картках'} · ${localItems.length}`}
      </button>}
    </div>
    {!showLocal && <div className="pl-filters">
      <TextInput size="xs" aria-label={source ? 'Пошук основних товарів' : 'Пошук для підбору'} placeholder="Код, назва або артикул"
        value={search} leftSection={<IconSearch size={14} />}
        rightSection={search && <ActionIcon size="xs" variant="subtle" color="gray" aria-label="Очистити пошук" onClick={() => { setSearch(''); setPage(1) }}><IconX size={13} /></ActionIcon>}
        onChange={event => { setSearch(event.currentTarget.value); setPage(1) }} />
      <Select size="xs" searchable clearable filter={smartOptionsFilter} data={categories}
        aria-label={source ? 'Категорія основних товарів' : 'Категорія для підбору'}
        placeholder="Усі категорії" nothingFoundMessage="Категорію не знайдено" value={category}
        onChange={value => { setCategory(value); setPage(1) }} />
    </div>}
    <div className="pl-tools">
      <span>{showLocal ? (source ? 'Вибрані картки' : 'У вибраних картках') : 'Знайдено'} · {busy ? '…' : count}</span>
      {source && (showLocal
        ? <button type="button" disabled={!selected.length} onClick={() => onChange([])}>Зняти вибір</button>
        : <button type="button" disabled={!rows.length || (!all && selected.length + available.length > maxSources)}
            onClick={() => onChange(all ? selected.filter(item => !rows.some(r => r.id === item.id)) : [...selected, ...available])}>
            {all ? 'Зняти зі сторінки' : 'Вибрати сторінку'}
          </button>)}
    </div>
    <div className="pl-items" key={showLocal ? 'local' : JSON.stringify(query)}>
      {busy ? <p className="pl-message" role="status">Шукаємо товари…</p>
        : error ? <p className="pl-message">Не вдалося завантажити товари. <Button variant="subtle" size="xs" onClick={result.reload}>Повторити</Button></p>
        : !rows.length ? <p className="pl-message">{showLocal ? (source ? 'Виберіть товари в каталозі.' : 'У вибраних картках ще немає таких зв’язків.') : 'За цими умовами товарів немає.'}</p>
        : rows.map(item => {
          const checked = choices.has(item.id)
          const blocked = !checked && (exclude.has(item.id) || selected.length >= limit || (item.isArchived && !onlyExisting))
          return <button key={item.id} type="button" className="pl-option" aria-pressed={checked} disabled={blocked}
            title={exclude.has(item.id) ? 'Товар уже вибрано в іншій колонці' : item.name}
            onClick={() => toggle(item)}>
            {source && <span className="pl-tick">{checked && <IconCheck size={14} stroke={3} />}</span>}
            <LinkProduct item={item} />
            {!source && <span className="pl-plus">{checked ? <IconCheck size={17} /> : <IconPlus size={17} />}</span>}
          </button>
        })}
    </div>
    <div className="pl-pager">
      <span>{source ? `Вибрано ${selected.length} / ${limit}` : 'До 10 позицій у картці'}</span>
      {!showLocal && <div>
        <ActionIcon size="sm" color="gray" variant="default" aria-label="Попередня сторінка" disabled={page <= 1 || busy} onClick={() => setPage(page - 1)}><IconChevronLeft size={15} /></ActionIcon>
        <span>{page} / {result.data?.totalPages || 1}</span>
        <ActionIcon size="sm" color="gray" variant="default" aria-label="Наступна сторінка" disabled={busy || page >= (result.data?.totalPages ?? 1)} onClick={() => setPage(page + 1)}><IconChevronRight size={15} /></ActionIcon>
      </div>}
    </div>
  </section>
}
