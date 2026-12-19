import { ActionIcon, Group, Select, Stack, Text } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { IconArrowDown, IconArrowUp, IconX } from '@tabler/icons-react'
import { useState } from 'react'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { serverPassthroughFilter } from '@/shared/lib/smartSelect'
import { getProducts, type Product } from '../api/catalogApi'

export type LinkedProduct = NonNullable<Product['complements']>[number]

type Props = {
  kind: 'complements' | 'alternatives' | 'bulk'
  exclude: string[]
  value: LinkedProduct[]
  onChange: (items: LinkedProduct[]) => void
  disabled: boolean
  error?: string
}

const hints = {
  complements: 'Для сторінки товару й кошика. Залиште поле порожнім для автоматичного підбору в кошику.',
  alternatives: 'Заміни на сторінці товару. Без ручного вибору магазин показує схожі товари.',
  bulk: 'Нові позиції додадуться в кінець списку. Повтори пропустимо. Ліміт у кожній картці — 10.',
}

export function ProductComplementsField({ kind, exclude, value, onChange, disabled, error }: Props) {
  const [search, setSearch] = useState('')
  const [term] = useDebouncedValue(search.trim(), 250)
  const full = value.length >= 10
  const ready = term.length >= 2 && term === search.trim() && !disabled && !full
  const results = useApiQuery(`catalog-products:complements:${term}`,
    (signal) => getProducts({ q: term, visible: true, page: 1, pageSize: 50 }, signal),
    { enabled: ready })
  const skip = new Set([...exclude, ...value.map((item) => item.id)])
  const choices = ready ? results.data?.items.filter((item) => !skip.has(item.id)) ?? [] : []
  const message = search.trim().length < 2 ? 'Введіть хоча б 2 символи'
    : !ready || results.isLoading ? 'Шукаємо…'
    : results.status !== 'ready' ? 'Не вдалося завантажити товари'
    : 'Немає інших доступних товарів'
  const title = kind === 'alternatives' ? 'Аналоги' : 'Супутні товари'

  function move(from: number, to: number) {
    const next = [...value]
    const [item] = next.splice(from, 1)
    next.splice(to, 0, item)
    onChange(next)
  }

  return (
    <Stack gap={6} mt="xs">
      <Select
        label={`${title} · ${value.length}/10`}
        description={hints[kind]}
        placeholder={full ? 'Додано 10 товарів' : 'Внутрішній код, назва або артикул'}
        searchable disabled={disabled || full} error={error}
        filter={serverPassthroughFilter} nothingFoundMessage={message}
        searchValue={search} onSearchChange={setSearch}
        value={null}
        data={choices.map((item) => ({
          value: item.id,
          label: `${item.internalCode || item.sku} · ${item.displayName || item.name}`,
        }))}
        onChange={(id) => {
          const row = choices.find((item) => item.id === id)
          if (!row) return
          onChange([...value, {
            id: row.id, name: row.displayName || row.name, sku: row.sku,
            internalCode: row.internalCode ?? null, isArchived: false,
          }])
          setSearch('')
        }}
      />
      {value.map((item, index) => (
        <Group key={item.id} gap={4} wrap="nowrap">
          <Text size="xs" c="dimmed" w={18}>{index + 1}.</Text>
          <Text size="sm" flex={1} style={{ minWidth: 0, overflowWrap: 'anywhere' }}>
            <strong>{item.internalCode || item.sku}</strong> · {item.name}{item.isArchived && ' (архів)'}
          </Text>
          {!disabled && <>
            <ActionIcon type="button" variant="subtle" color="gray" aria-label={`Вище — ${item.name}`}
              disabled={index === 0} onClick={() => move(index, index - 1)}><IconArrowUp size={16} /></ActionIcon>
            <ActionIcon type="button" variant="subtle" color="gray" aria-label={`Нижче — ${item.name}`}
              disabled={index === value.length - 1} onClick={() => move(index, index + 1)}><IconArrowDown size={16} /></ActionIcon>
            <ActionIcon type="button" variant="subtle" color="red" aria-label={`Прибрати — ${item.name}`}
              onClick={() => onChange(value.filter((entry) => entry.id !== item.id))}><IconX size={16} /></ActionIcon>
          </>}
        </Group>
      ))}
    </Stack>
  )
}
