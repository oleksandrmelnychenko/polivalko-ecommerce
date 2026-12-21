import { ActionIcon, Alert, Button, Group, SegmentedControl, Select } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { IconArrowDown, IconArrowUp, IconArrowsExchange, IconCheck, IconLink, IconListCheck, IconPlus, IconX } from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import { useLocation } from 'react-router-dom'
import { api } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { invalidateApiCache, useApiQuery } from '@/shared/api/useApiQuery'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { LeaveGuard } from '@/shared/ui/LeaveGuard'
import { PageHeader } from '@/shared/ui/PageHeader'
import { getCategories } from '../api/catalogApi'
import { LinkProduct, LinkProductList } from '../components/LinkProductList'
import { consoleCategoryOptions } from '../lib/categoryTree'
import { initialSources, planChanges, type LinkItem, type LinkKind, type LinkMode, type LinkPlan } from '../lib/productLinks'
import './product-links.css'

const types = { complements: 'Супутні товари', alternatives: 'Аналоги' }
const modes = {
  add: { label: 'Додати до наявних', hint: 'Збережемо наявний порядок, нові позиції додамо в кінець. Повтори пропустимо.' },
  replace: { label: 'Замінити список', hint: 'У кожній вибраній картці залишиться тільки ця підбірка у вказаному порядку.' },
  remove: { label: 'Прибрати окремі позиції', hint: 'Виберіть позиції з наявних зв’язків. Решту залишимо без змін.' },
  clear: { label: 'Очистити список', hint: 'Приберемо всі ручні зв’язки цього типу у вибраних картках.' },
}
type Draft = { mode: LinkMode; items: LinkItem[] }
const emptyDraft: Draft = { mode: 'add', items: [] }

function names(ids: string[], byId: Map<string, LinkItem>, fallback: string) {
  if (!ids.length) return <span className="pl-muted">{fallback}</span>
  return <ol>{ids.map(id => {
    const item = byId.get(id)
    return <li key={id}>{item ? <><b>{item.internalCode || item.sku}</b> · {item.name}{item.isArchived && ' (архів)'}</> : 'Недоступний товар'}</li>
  })}</ol>
}

function Preview({ plan, byId, kind }: { plan: LinkPlan; byId: Map<string, LinkItem>; kind: LinkKind }) {
  const fallback = kind === 'complements' ? 'Автопідбір у кошику' : 'Схожі товари'
  return <div className="pl-review">
    {plan.map(row => {
      const item = byId.get(row.productId)
      return <section key={row.productId}>
        <strong>{item?.internalCode || item?.sku} · {item?.name}</strong>
        {row.issue && <p className="pl-warning">{row.issue}</p>}
        {row.changed ? <div className="pl-compare">
          <div><h4>Було</h4>{names(row.before, byId, fallback)}</div>
          <div><h4>Стане</h4>{names(row.after, byId, fallback)}</div>
        </div> : <div className="pl-muted">Без змін</div>}
      </section>
    })}
  </div>
}

export function ProductLinksPage() {
  const state = useLocation().state as { sourceIds?: string[]; categoryId?: string } | null
  const [selectionRows, setSources] = useState<LinkItem[]>(() => initialSources(state?.sourceIds))
  const [kind, setKind] = useState<LinkKind>('complements')
  const [drafts, setDrafts] = useState<Record<LinkKind, Draft>>({ complements: emptyDraft, alternatives: emptyDraft })
  const [review, setReview] = useState<LinkPlan | null>(null)
  const [saving, setSaving] = useState(false)
  const [failure, setFailure] = useState('')
  const [success, setSuccess] = useState('')
  const categories = useApiQuery('catalog-categories', () => getCategories(), { staleTime: 180_000 })
  const options = useMemo(() => consoleCategoryOptions(categories.data ?? []), [categories.data])
  const selection = selectionRows.map(item => item.id).join(',')
  const [key] = useDebouncedValue(selection, 200)
  const enabled = !!key && key === selection
  const current = useApiQuery(`catalog-product-links:${key}`, signal => withCsrf(headers =>
    api.POST('/api/v1/console/catalog/products/links/read', { headers, body: key.split(','), signal, cache: 'no-store' })),
  { enabled })
  const data = enabled && current.status === 'ready' && !current.isFetching ? current.data : undefined
  const labels = new Map(data?.items.map(item => [item.id, item]))
  const sources = selectionRows.map(item => item.price ? item : labels.get(item.id) ?? item)
  const loadFailed = enabled && (current.status === 'error' || current.status === 'forbidden')
  const { mode, items } = drafts[kind]
  const clear = mode === 'clear'
  const remove = mode === 'remove'
  const active = clear || !!items.length
  const fallback = kind === 'complements' ? 'автоматичний підбір у кошику' : 'показ схожих товарів'
  const byId = new Map([...(data?.items ?? []), ...sources, ...items].map(item => [item.id, item]))
  const existing = Array.from(new Set(data?.rows.flatMap(row => row[kind]))).map(id => byId.get(id)!)
  const plan = active && data ? planChanges(data.rows, kind, mode, items) : []
  const changes = plan.filter(row => row.changed)
  const conflicts = plan.filter(row => row.issue)
  const sourceIds = new Set(sources.map(item => item.id))
  const pickIds = new Set(items.map(item => item.id))
  const dirty = Object.values(drafts).some(draft => draft.items.length > 0 || draft.mode === 'clear')

  function update(draft: Draft) {
    setSuccess('')
    setDrafts(previous => ({ ...previous, [kind]: draft }))
  }
  function move(index: number, offset: number) {
    const next = [...items]
    const [item] = next.splice(index, 1)
    next.splice(index + offset, 0, item)
    update({ mode, items: next })
  }
  function closeReview() {
    if (saving) return
    setReview(null)
    if (failure) current.reload()
    setFailure('')
  }
  async function save() {
    if (!review || saving || review.some(row => row.issue)) return
    const changes = review.filter(row => row.changed).map(({ productId, before, after }) => ({ productId, before, after }))
    if (!changes.length) return
    setSaving(true)
    try {
      const result = await withCsrf(headers => api.PUT('/api/v1/console/catalog/products/links', {
        headers, body: { kind, changes },
      }))
      if (!result.data) {
        setFailure(fieldErrors(result.error).links ?? problemMessage(result.error, 'Зв’язки не збережено. Оновіть перегляд.'))
        return
      }
      setReview(null)
      update(emptyDraft)
      setSuccess(`${types[kind]} · оновлено карток — ${result.data.updated}`)
      invalidateApiCache('catalog-product')
      current.reload()
    } catch {
      setFailure(NETWORK_ERROR)
    } finally {
      setSaving(false)
    }
  }

  return <div className="pl-builder">
    <PageHeader title="Конструктор зв’язків" />
    <LeaveGuard when={dirty || saving} />
    <div className="pl-top">
      <SegmentedControl aria-label="Тип зв’язку" value={kind} onChange={value => { setSuccess(''); setKind(value as LinkKind) }}
        data={(['complements', 'alternatives'] as const).map(value => ({
          value, label: <Group gap={5} wrap="nowrap">{value === 'complements' ? <IconLink size={16} /> : <IconArrowsExchange size={16} />}
            {types[value]}{drafts[value].items.length ? ` · ${drafts[value].items.length}` : ''}</Group>,
        }))} />
      {success ? <span className="pl-success" role="status"><IconCheck size={16} />{success}</span>
        : <span>{kind === 'complements' ? 'На сторінці товару та в кошику' : 'Заміни на сторінці товару'}</span>}
    </div>
    {categories.status === 'error' && <Alert color="orange">Категорії не завантажено. <button type="button" onClick={categories.reload}>Повторити</button></Alert>}
    <div className="pl-workspace">
      <LinkProductList source title="Основні товари" categories={options} initialCategory={state?.categoryId}
        selected={sources} onChange={next => { setSuccess(''); setSources(next) }} exclude={remove ? new Set() : pickIds} />
      {clear ? <section className="pl-panel">
        <div className="pl-heading"><h2><span>2</span>Наявні зв’язки</h2></div>
        <div className="pl-items">
          {!existing.length && <p className="pl-message">{sources.length ? 'Немає позицій для очищення.' : 'Виберіть основні товари.'}</p>}
          {existing.map(item => <div className="pl-picked" key={item.id}><LinkProduct item={item} /></div>)}
        </div>
      </section> : <LinkProductList key={kind + (remove ? '-remove' : '')} title={remove ? 'Що прибрати' : 'Добір товарів'}
        categories={options} existing={existing} onlyExisting={remove} selected={items}
        exclude={remove ? new Set() : sourceIds} onChange={next => update({ mode, items: next })} />}
      <section className="pl-panel pl-result" aria-label="Підбірка">
        <div className="pl-heading">
          <h2><span>3</span>{types[kind]}</h2>
          <b>{clear ? 'Очищення' : `${items.length}/10`}</b>
        </div>
        <div className="pl-settings">
          <Select size="xs" aria-label="Дія зі списком" allowDeselect={false} value={mode}
            data={Object.entries(modes).map(([value, option]) => ({ value, label: option.label }))}
            onChange={value => {
              if (!value || value === mode) return
              update({ mode: value as LinkMode, items: remove || value === 'clear' || value === 'remove' ? [] : items })
            }} />
          {sources.length === 1 && existing.length > 0 && !items.length && !remove && !clear &&
            <Button size="compact-xs" variant="subtle" onClick={() => update({ mode: 'replace', items: existing })}>Редагувати наявний список · {existing.length}</Button>}
        </div>
        <div className="pl-tools pl-hint-bar">
          <span>{modes[mode].hint}{clear && ` Повернеться ${fallback}.`}</span>
        </div>
        <div className="pl-items">
          {!items.length && <div className="pl-empty">
            {clear ? <IconListCheck size={26} /> : <IconPlus size={26} />}
            <strong>{clear ? 'Перевірте список перед очищенням' : remove ? 'Виберіть позиції для вилучення' : 'Додайте товари до списку'}</strong>
            {!clear && !remove && <span>Порядок можна змінити стрілками. Відсутні товари магазин приховає.</span>}
          </div>}
          {items.map((item, index) => <div className="pl-picked" key={item.id}>
            <span className="pl-no">{index + 1}</span>
            <LinkProduct item={item} />
            <div className="pl-order">
              {!remove && <>
                <ActionIcon variant="subtle" color="gray" aria-label={`Вище — ${item.name}`} disabled={!index} onClick={() => move(index, -1)}><IconArrowUp size={16} /></ActionIcon>
                <ActionIcon variant="subtle" color="gray" aria-label={`Нижче — ${item.name}`} disabled={index === items.length - 1} onClick={() => move(index, 1)}><IconArrowDown size={16} /></ActionIcon>
              </>}
              <ActionIcon variant="subtle" color="red" aria-label={`Вилучити з підбірки — ${item.name}`} onClick={() => update({ mode, items: items.filter(entry => entry.id !== item.id) })}><IconX size={16} /></ActionIcon>
            </div>
          </div>)}
        </div>
        <div className="pl-submit">
          {loadFailed ? <Alert color="red">{problemMessage(current.problem, 'Не вдалося отримати зв’язки.')} <Button size="compact-xs" variant="subtle" onClick={current.reload}>Повторити</Button></Alert>
            : <div aria-live="polite" className={conflicts.length ? 'pl-warning' : undefined}>
              {!sources.length ? 'Виберіть основні товари' : !data ? 'Завантажуємо зв’язки…'
                : !active ? `Вибрано карток — ${sources.length} · зі зв’язками — ${data.rows.filter(row => row[kind].length).length}`
                : conflicts.length ? `Потрібна перевірка карток — ${conflicts.length}`
                : changes.length ? `Зміниться карток — ${changes.length} із ${sources.length}` : 'У вибраних картках нічого не зміниться'}
            </div>}
          <Button fullWidth disabled={!changes.length && !conflicts.length} leftSection={<IconListCheck size={17} />}
            onClick={() => setReview(plan)}>Переглянути зміни</Button>
        </div>
      </section>
    </div>
    {review && <AppModal opened title={`${types[kind]} · ${modes[mode].label.toLowerCase()}`} size="lg"
      onClose={closeReview} closeOnClickOutside={!saving} closeOnEscape={!saving} withCloseButton={!saving}>
      <p className="pl-summary">Вибрано карток — {review.length}. Зміниться — {review.filter(row => row.changed).length}.</p>
      {review.some(row => row.issue) && <Alert color="red">Виправте позначені картки. До цього збереження недоступне.</Alert>}
      <Preview plan={[...review].sort((a, b) => Number(!!b.issue) - Number(!!a.issue))} kind={kind} byId={byId} />
      {failure && <Alert color="red" role="alert">{failure}</Alert>}
      <AppModalFooter>
        <Button variant="default" disabled={saving} onClick={closeReview}>{failure ? 'Оновити перегляд' : 'До конструктора'}</Button>
        <Button color={remove || clear ? 'red' : undefined} loading={saving} disabled={!!failure || review.some(row => row.issue)} onClick={save}>
          Застосувати зміни
        </Button>
      </AppModalFooter>
    </AppModal>}
  </div>
}
