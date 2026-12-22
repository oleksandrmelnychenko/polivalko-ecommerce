import { Alert, Button, Group, Paper, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import { IconRefresh, IconSearch } from '@tabler/icons-react'
import type { components } from '@polivalko/shared/api/schema'
import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { readBusiness } from '@/shared/api/readBusiness'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { formatPrice, formatUnitLabel } from '@/shared/lib/salesFormat'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { ProductMeta } from '@/shared/ui/ProductCode'
import { addDaysIso, diffDaysInclusive, kyivTodayIso, readPeriod } from '../lib/insights'

type Supplier = { value: string; label: string; aliases?: string[] }
type Report = components['schemas']['SupplierMovementReport']
const units = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 4 })
const pageSize = 50

export default function SupplierMovementPage() {
  const [params] = useSearchParams()
  const today = kyivTodayIso()
  const [from, setFrom] = useState(() => addDaysIso(today, 1 - readPeriod(params)))
  const [to, setTo] = useState(today)
  const [supplier, setSupplier] = useState(params.get('supplier'))
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const valid = Boolean(from && to && from <= to && to <= today && diffDaysInclusive(from, to) <= 366)
  const options = useApiQuery('supplier-options:' + to,
    signal => readBusiness<Supplier[]>('supplier-options', 'to=' + to, signal), { enabled: !!to, staleTime: 120000 })
  const selected = options.data?.find(o => o.value === supplier || (!!supplier && o.aliases?.includes(supplier)))
  const filter = new URLSearchParams({ from, to, supplier: selected?.value ?? '' })
  const query = useApiQuery('movement:' + filter,
    signal => readBusiness<Report>('supplier-movement', filter.toString(), signal), { enabled: valid && !!selected })
  const report = query.data
  const needle = search.trim().toLowerCase().replace(/[\s-]+/g, '')
  const rows = (report?.products ?? []).filter(row => !needle ||
    [row.name, row.code, row.sku].some(part => part?.toLowerCase().replace(/[\s-]+/g, '').includes(needle)))
  const missing = rows.reduce((n, row) => n + row.lines - row.costedLines, 0)
  const partial = missing > 0 || !!report?.incompleteProducts || !!report?.excluded
  const total = rows.reduce((n, row) => n + Number(row.coveredCost), 0)
  const hasCost = rows.some(row => row.costedLines > 0)
  const pages = Math.max(1, Math.ceil(rows.length / pageSize))
  const offset = (Math.min(page, pages) - 1) * pageSize
  const reset = () => { setPage(1); setSearch('') }

  return <Stack gap="sm">
    <PageHeader title="Рух за постачальником" />
    <Paper withBorder radius="md" p="sm">
      <Stack gap="xs">
        <Group align="end" gap="xs">
          <Select label="Постачальник" searchable flex="1 1 220px" miw={0} size="sm" data={options.data ?? []}
            value={selected?.value ?? null} onChange={value => { setSupplier(value); reset() }}
            placeholder={options.isLoading ? 'Завантаження…' : 'Оберіть постачальника'}
            nothingFoundMessage="Постачальника не знайдено" />
          <AppDateInput label="Від" size="sm" w={148} value={from} max={to} clearable={false}
            onChange={v => { setFrom(v); reset() }} />
          <AppDateInput label="До" size="sm" w={148} value={to} min={from} max={today} clearable={false}
            onChange={v => { setTo(v); reset() }} />
          <Button variant="default" leftSection={<IconRefresh size={15} />} disabled={!selected || !valid}
            loading={query.isFetching} onClick={() => query.reload()}>Оновити</Button>
        </Group>
        <Text size="sm" c="dimmed">Продажі за вирахуванням повернень покупців. Постачальник визначається на кінець періоду.</Text>
      </Stack>
    </Paper>
    {!valid ? <Alert color="orange">Оберіть період до 366 днів.</Alert>
      : !options.data ? <PageState kind={options.status === 'ready' ? 'empty' : options.status} onRetry={options.reload} />
      : !selected ? <PageState kind="empty" title={supplier ? 'Для цієї дати постачальника не знайдено' : 'Оберіть постачальника для перегляду продажів'} />
      : !report ? <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
      : <Paper withBorder radius="md" p="sm">
        <Stack gap="sm">
          <Group justify="space-between" gap="xs">
            <div>
              <Text size="sm" c="dimmed">{needle ? 'За пошуком' : 'Разом'} у цінах закупівлі · позицій {rows.length}</Text>
              <Text size="xl" fw={700}>{hasCost ? formatPrice(total) : '—'}{partial && hasCost ? ' · частково' : ''}</Text>
            </div>
            <TextInput aria-label="Пошук товару" placeholder="Код, артикул або назва" size="sm"
              leftSection={<IconSearch size={16} />} value={search}
              onChange={e => { setSearch(e.currentTarget.value); setPage(1) }} />
          </Group>
          {partial && <Alert color="orange">Підсумок охоплює лише підтверджені суми. Рядків без ціни — {missing}.
            {!!report.incompleteProducts && ' Є неповні дані про товари.'}
            {!!report.excluded && ' Частина документів не увійшла у звіт.'}</Alert>}
          {rows.length ? <Table verticalSpacing="xs" horizontalSpacing="xs" highlightOnHover layout="fixed" fz="sm">
            <Table.Thead><Table.Tr>
              <Table.Th>Товар</Table.Th>
              <Table.Th ta="right" w="23%">Кількість</Table.Th>
              <Table.Th ta="right" w="29%">Сума закупівлі</Table.Th>
            </Table.Tr></Table.Thead>
            <Table.Tbody>{rows.slice(offset, offset + pageSize).map((row, i) => (
              <Table.Tr key={offset + i}>
                <Table.Td style={{ overflowWrap: 'anywhere' }}>{row.name}<div><ProductMeta code={row.code} sku={row.sku} /></div></Table.Td>
                <Table.Td ta="right">{units.format(Number(row.netQuantity))} {formatUnitLabel(row.salesUnit === 'catalog-base' ? null : row.salesUnit, '')}</Table.Td>
                <Table.Td ta="right">
                  {row.costedLines ? formatPrice(Number(row.coveredCost)) : '—'}
                  {row.costedLines < row.lines && <Text size="xs" c="orange.9">{row.costedLines ? 'Частково' : 'Без ціни'}</Text>}
                </Table.Td>
              </Table.Tr>
            ))}</Table.Tbody>
          </Table> : <PageState kind="empty" title={needle ? 'Збігів немає' : 'За цей період руху немає'} />}
          {pages > 1 && <Paginator page={Math.min(page, pages)} pageSize={pageSize} totalPages={pages} onPageChange={setPage} />}
        </Stack>
      </Paper>}
  </Stack>
}
