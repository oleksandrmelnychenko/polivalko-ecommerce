import { ActionIcon, Button, Select, Tooltip } from '@mantine/core'
import { IconAdjustmentsHorizontal, IconFilterOff, IconPlus, IconRefresh } from '@tabler/icons-react'
import { useCallback, useMemo } from 'react'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, problemCode, problemMessage, type Problem } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { CatalogEditorModal } from '../components/CatalogEditorModal'
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog'
import { FilterBar } from '@/shared/ui/FilterBar'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { notifySuccess } from '@/shared/ui/notify'
import { DictionaryLayout } from '../components/DictionaryLayout'
import { PageHeader } from '@/shared/ui/PageHeader'
import { getProductCounts } from '../api/catalogApi'
import { deleteAttribute, getAttributeDetails, getAttributes, type AttributeDefinition } from '../api/dictionariesApi'
import { AttributeDetailPane } from '../components/AttributeDetailPane'
import { AttributeForm } from '../components/AttributeForm'
import { AttributeListPane } from '../components/AttributeListPane'
import { EditorDrawerFooter } from '../components/EditorDrawerFooter'
import { listEmptyText } from '../components/ListEmpty'
import { ListSearch } from '../components/ListSearch'
import { attributeIcon } from '../lib/attributeIcons'
import { ATTRIBUTE_KIND_OPTIONS, searchAttributes, sortAttributes } from '../lib/attributes'
import { useEditorDrawer } from '../lib/useEditorDrawer'
import { useListParams } from '../lib/useListParams'
import '../components/catalog.css'
import '../components/catalog-dictionaries.css'
import '@/shared/ui/split/split.css'
import '../components/catalog-detail.css'

const FORM_ID = 'catalog-attribute-form'
const PARAM_KEYS = ['q', 'kind', 'usage'] as const
const USAGE_OPTIONS = [
  { value: 'filters', label: 'Є фільтром' },
  { value: 'unused', label: 'Без товарів' },
]
const VALID_KINDS = new Set<string>(ATTRIBUTE_KIND_OPTIONS.map((option) => option.value))
const VALID_USAGES = new Set<string>(USAGE_OPTIONS.map((option) => option.value))
const SELECT_KEYS = ['id'] as const
const countFormat = new Intl.NumberFormat('uk-UA')

function deleteProblemText(error: unknown): string {
  const problem = error as Problem | undefined
  if (problemCode(problem) === 'attributes.in_filters') {
    const count = Number(problem?.categoryCount)
    const where = Number.isFinite(count) && count > 0 ? ` у категоріях (${count})` : ''
    return `Характеристика є фільтром${where}. Спершу приберіть її з фільтрів категорій, потім видаліть.`
  }
  return problemMessage(problem, 'Характеристику не видалено.')
}

export function AttributesPage() {
  const { can } = usePermissions()
  const attributes = useApiQuery('catalog-attributes', () => getAttributes())
  const { values, set, reset } = useListParams(PARAM_KEYS)
  const drawer = useEditorDrawer<AttributeDefinition>()
  const { open, current } = drawer

  const all = useMemo(() => sortAttributes(attributes.data ?? []), [attributes.data])
  const activeKind = VALID_KINDS.has(values.kind) ? values.kind : ''
  const activeUsage = VALID_USAGES.has(values.usage) ? values.usage : ''
  const rows = useMemo(() => {
    const byFacet = all.filter(
      (row) =>
        (!activeKind || row.kind === activeKind) &&
        (activeUsage !== 'filters' || row.categoryCount > 0) &&
        (activeUsage !== 'unused' || row.productCount === 0),
    )
    return values.q ? searchAttributes(byFacet, values.q) : byFacet
  }, [all, activeKind, activeUsage, values.q])
  const filtered = Boolean(values.q || activeKind || activeUsage)
  const nextSortOrder = all.length ? Math.max(...all.map((row) => row.sortOrder)) + 10 : 10

  const { values: picked, set: pick } = useListParams(SELECT_KEYS)
  const selected = rows.find((row) => row.id === picked.id) ?? rows[0] ?? null
  const selectedId = selected?.id ?? null
  const selectAttribute = useCallback((id: string) => pick({ id }), [pick])
  const productCounts = useApiQuery('catalog-products-counts', () => getProductCounts(), { enabled: can(PermissionKeys.Catalog.ViewProducts) })
  const details = useApiQuery(`catalog-attribute-details:${selectedId}`, () => getAttributeDetails(selectedId ?? ''), { enabled: Boolean(selectedId) })

  function saved(next: AttributeDefinition | undefined) {
    drawer.setOpened(false)
    notifySuccess(next && current && next.name !== current.name ? `Характеристику перейменовано на «${next.name}».` : 'Характеристику збережено.')
    attributes.reload()
    details.reload()
  }

  async function remove() {
    if (!current) return
    drawer.setBusy(true)
    try {
      const result = await withCsrf((headers) => deleteAttribute(headers, current.id))
      drawer.setConfirming(false)
      if (result.response.ok) {
        drawer.setOpened(false)
        notifySuccess(`Характеристику «${current.name}» видалено з довідника.`)
        attributes.reload()
      } else {
        drawer.setActionError(deleteProblemText(result.error))
      }
    } catch {
      drawer.setConfirming(false)
      drawer.setActionError(NETWORK_ERROR)
    }
    drawer.setBusy(false)
  }

  return (
    <ListPage className="catalog-dictionary-page">
      <PageHeader
        title="Характеристики"
        actions={
          <Button leftSection={<IconPlus size={16} stroke={1.8} />} onClick={() => open(null)}>
            Нова характеристика
          </Button>
        }
      />

      <FilterBar
        activeCount={[activeKind, activeUsage].filter(Boolean).length}
        search={<ListSearch value={values.q} placeholder="Назва, синонім або одиниця…" onChange={(q) => set({ q })} />}
        actions={
          <>
            {filtered ? (
              <Tooltip label="Скинути">
                <ActionIcon variant="default" aria-label="Скинути фільтри" onClick={reset}>
                  <IconFilterOff size={17} stroke={1.7} />
                </ActionIcon>
              </Tooltip>
            ) : null}
            {attributes.data ? (
              <span className="app-filter-summary catalog-summary">
                {filtered ? `Знайдено: ${countFormat.format(rows.length)} з ${countFormat.format(all.length)}` : `Характеристик: ${countFormat.format(all.length)}`}
              </span>
            ) : null}
            <Tooltip label="Оновити">
              <ActionIcon variant="subtle" color="gray" aria-label="Оновити" loading={attributes.isFetching} onClick={attributes.reload}>
                <IconRefresh size={16} />
              </ActionIcon>
            </Tooltip>
          </>
        }
      >
        <Select label="Тип" placeholder="Усі типи" data={ATTRIBUTE_KIND_OPTIONS} value={activeKind || null} clearable onChange={(kind) => set({ kind })} />
        <Select label="Використання" placeholder="Усі" data={USAGE_OPTIONS} value={activeUsage || null} clearable onChange={(usage) => set({ usage })} />
      </FilterBar>

      <ListPageBody>
        <DictionaryLayout picked={Boolean(selectedId && picked.id === selectedId)} onBack={() => pick({ id: null })}>
          <AttributeListPane
            rows={attributes.status === 'error' || attributes.status === 'forbidden' ? [] : rows}
            selectedId={selectedId}
            isLoading={attributes.isLoading}
            isFetching={attributes.isFetching}
            emptyText={listEmptyText(
              attributes,
              'Не вдалося завантажити характеристики.',
              filtered ? 'Нічого не знайдено.' : 'Довідник порожній. Додайте першу характеристику.',
            )}
            onSelect={selectAttribute}
          />
          <AttributeDetailPane attribute={selected} details={details} totalProducts={productCounts.data?.all ?? null} onEdit={open} />
        </DictionaryLayout>
      </ListPageBody>

      <CatalogEditorModal
        icon={current ? attributeIcon(current) : IconAdjustmentsHorizontal}
        opened={drawer.opened}
        onClose={drawer.close}
        dirty={drawer.dirty}
        title={current ? `Характеристика «${current.name}»` : 'Нова характеристика'}
        size="compact"
        closeOnEscape={!drawer.busy}
        footer={<EditorDrawerFooter formId={FORM_ID} busy={drawer.busy} onCancel={drawer.close} onDelete={current ? () => drawer.setConfirming(true) : undefined} />}
      >
        {drawer.editing ? (
          <AttributeForm
            key={drawer.editing.key}
            formId={FORM_ID}
            attribute={drawer.editing.item}
            nextSortOrder={nextSortOrder}
            error={drawer.actionError}
            onBusy={drawer.setBusy}
            onSaved={saved}
            onDirty={drawer.setDirty}
          />
        ) : null}
      </CatalogEditorModal>

      <ConfirmDialog
        opened={drawer.confirming}
        title="Видалити характеристику"
        message={
          current
            ? `«${current.name}» зникне з довідника.${current.productCount ? ` Значення в товарах (${current.productCount}) залишаться.` : ''} Скасувати видалення не можна.`
            : ''
        }
        confirmLabel="Видалити характеристику"
        danger
        busy={drawer.busy}
        onConfirm={() => void remove()}
        onClose={() => drawer.setConfirming(false)}
      />
    </ListPage>
  )
}
