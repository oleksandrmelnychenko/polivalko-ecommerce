import { Alert, Button, Group, Loader, Select, Stack, TextInput } from '@mantine/core'
import { useCallback, useMemo, useState, type FormEvent } from 'react'
import { IconBox, IconClipboardList, IconBuildingWarehouse } from '@tabler/icons-react'
import type { components } from '@polivalko/shared/api/schema'
import { api } from '@/shared/api/client'
import { serverPassthroughFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { problemMessage } from '@/shared/api/problem'
import { useAccountingAsyncSelect } from './lib/accountingSearch'
import { save, useRegister, type Ref } from './api'

type CatalogProductRow = components['schemas']['ConsoleProductListItemDto']

export function StockOpeningForm({ close, saved }: { close: () => void; saved: () => void }) {
  const [dialog, setDialog] = useState<'open' | 'closed' | 'saved'>('open')
  const [id] = useState(() => crypto.randomUUID())
  const [orgId, setOrg] = useState<string | null>(null)
  const [storeId, setStore] = useState<string | null>(null)
  const [product, setProduct] = useState<Ref | null>(null)
  const [quantity, setQuantity] = useState('')
  const [reference, setReference] = useState('')
  const [day, setDay] = useState(() => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date()))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const refs = useRegister<{ organizations: Ref[]; stores: Ref[] }>('references')
  const organizations = refs.data?.organizations ?? []
  const stores = refs.data?.stores ?? []
  const effectiveOrgId = orgId ?? (organizations.length === 1 ? organizations[0].id : null)
  const effectiveStoreId = storeId ?? (stores.length === 1 ? stores[0].id : null)
  const searchCatalogProducts = useCallback(async (q: string, signal: AbortSignal): Promise<CatalogProductRow[]> => {
    const res = await api.GET('/api/v1/console/catalog/products', {
      params: { query: { q, page: 1, pageSize: 25 } },
      signal,
    })
    return res.response.ok && res.data ? res.data.items : []
  }, [])
  const productSearch = useAccountingAsyncSelect<CatalogProductRow>({
    search: searchCatalogProducts,
    minLength: 2,
    debounceMs: 250,
  })
  const items = useMemo(() => {
    const list = productSearch.items.map((p) => ({ value: p.id, label: (p.displayName || p.name) + ' · ' + p.sku }))
    if (product && !list.some((i) => i.value === product.id)) {
      list.unshift({ value: product.id, label: product.title })
    }
    return list
  }, [product, productSearch.items])
  const options = (refsList: Ref[]) => refsList.map((r) => ({ value: r.id, label: r.title }))
  async function submit(e: FormEvent) {
    e.preventDefault()
    if (busy || !effectiveOrgId || !effectiveStoreId || !product) return
    setBusy(true)
    setError('')
    try {
      const result = await save('warehouse/openings', {
        id,
        orgId: effectiveOrgId,
        storeId: effectiveStoreId,
        productId: product.id,
        quantity: Number(quantity),
        day,
        reference,
      })
      if (result.response.ok) {
        setDialog('saved')
        return
      }
      setError(problemMessage(result.error, 'Не вдалося ввести початковий залишок.'))
    } catch {
      setError('Перевірте з’єднання та повторіть збереження.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <AppEditorModal opened={dialog === 'open'} onClose={() => { if (!busy) setDialog('closed') }}
      onExitTransitionEnd={dialog === 'saved' ? saved : close}
      className="ledger-editor warehouse-modal"
      title={<MetricLabel icon={IconClipboardList}>Початковий залишок</MetricLabel>}
      footer={<Group gap="xs">
        <Button variant="default" disabled={busy} onClick={() => setDialog('closed')}>Скасувати</Button>
        <Button loading={busy} type="submit" form={'opening-' + id} disabled={!product || !effectiveOrgId || !effectiveStoreId}>Ввести залишок</Button>
      </Group>}>
      <form id={'opening-' + id} onSubmit={submit}>
        <Stack gap="sm">
          <section className="ledger-form-block">
            <MetricLabel icon={IconBuildingWarehouse}>Місце обліку</MetricLabel>
            <Select
              label="Організація"
              required
              searchable
              filter={smartOptionsFilter}
              data={options(organizations)}
              value={effectiveOrgId}
              onChange={setOrg}
            />
            <Select
              label="Склад"
              required
              searchable
              filter={smartOptionsFilter}
              data={options(stores)}
              value={effectiveStoreId}
              onChange={setStore}
            />
            {refs.status === 'error' && <Button variant="default" onClick={refs.reload}>Повторити завантаження складів</Button>}
          </section>
          <section className="ledger-form-block">
            <MetricLabel icon={IconBox}>Облік товару</MetricLabel>
            <Select
              label="Товар"
              required
              searchable
              clearable
              filter={serverPassthroughFilter}
              rightSection={productSearch.loading ? <Loader size={14} /> : undefined}
              placeholder="Назва, артикул або штрихкод від двох символів"
              searchValue={productSearch.searchValue}
              onSearchChange={productSearch.onSearchChange}
              nothingFoundMessage={
                productSearch.loading
                  ? 'Пошук…'
                  : productSearch.searchValue.trim().length < 2
                    ? 'Введіть щонайменше 2 символи'
                    : 'Нічого не знайдено'
              }
              data={items}
              value={product?.id ?? null}
              onChange={(v, item) => {
                setProduct(v && item ? { id: v, title: item.label } : null)
                productSearch.markSelectedLabel(item?.label ?? null)
              }}
            />
            <Group>
              <TextInput
                label="Звірена кількість"
                type="number"
                required
                min="0"
                max="1000000000"
                step="0.001"
                value={quantity}
                onChange={(e) => setQuantity(e.currentTarget.value)}
              />
              <AppDateInput label="На дату" required clearable={false} value={day} onChange={setDay} />
            </Group>
            <TextInput
              label="Документ-підстава"
              placeholder="Номер інвентаризаційної відомості"
              maxLength={150}
              required
              value={reference}
              onChange={(e) => setReference(e.currentTarget.value)}
            />
          </section>
          {error && <Alert role="alert" color="red">{error}</Alert>}
        </Stack>
      </form>
    </AppEditorModal>
  )
}
