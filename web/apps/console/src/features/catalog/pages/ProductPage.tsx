import { Alert, Button, Group } from '@mantine/core'
import { IconHistory, IconArchive, IconCheck, IconCircleCheck, IconDeviceFloppy, IconEditOff, IconLock, IconPackage } from '@tabler/icons-react'
import { formatDateTime } from '@polivalko/shared/lib/format'
import { useCallback, useMemo, useState } from 'react'
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom'
import { Can, usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { useOverlayDocumentTitle } from '@/shared/lib/useDocumentTitle'
import { useRouteModal } from '@/shared/lib/useRouteModal'
import { CatalogEditorModal } from '../components/CatalogEditorModal'
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog'
import { withCsrf } from '@/shared/api/csrf'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { ProductsPage } from './ProductsPage'
import { PageState } from '@/shared/ui/PageState'
import { getCategories, getProduct, setProductArchive, setProductEdited, type Product } from '../api/catalogApi'
import { getBrands, getLabels } from '../api/dictionariesApi'
import { ProductEditorForm } from '../components/ProductEditorForm'
import { ProductEditorImages } from '../components/ProductEditorImages'
import { ProductEditorNavkolo } from '../components/ProductEditorNavkolo'
import { categorySearchMeta, consoleCategoryOptions } from '../lib/categoryTree'
import { productName } from '../lib/productFilters'
import { withUniqueImages } from '../lib/productImages'
import '../components/catalog.css'

const FORM_ID = 'catalog-product-form'

export function ProductPage() {
  const { id = '' } = useParams<{ id: string }>()
  const { can } = usePermissions()
  const product = useApiQuery(`catalog-product:${id}`, () => getProduct(id))
  const categoriesQuery = useApiQuery('catalog-categories', () => getCategories(), { staleTime: 180_000 })
  const brandsQuery = useApiQuery('catalog-brands', () => getBrands(), { staleTime: 180_000 })
  const labelsQuery = useApiQuery('catalog-labels', () => getLabels(), { staleTime: 180_000 })
  const categories = useMemo(() => consoleCategoryOptions(categoriesQuery.data ?? []), [categoriesQuery.data])
  const categoryMeta = useMemo(() => categorySearchMeta(categoriesQuery.data ?? []), [categoriesQuery.data])
  const brands = brandsQuery.status === 'ready' ? (brandsQuery.data ?? null) : null
  const labels = labelsQuery.status === 'ready' ? (labelsQuery.data ?? null) : null
  const dictionariesSettled = brandsQuery.status !== 'loading' && labelsQuery.status !== 'loading' && categoriesQuery.status !== 'loading'
  const [formKey, setFormKey] = useState('')
  const [saving, setSaving] = useState(false)
  const [photosBusy, setPhotosBusy] = useState(false)
  const [viewingPhoto, setViewingPhoto] = useState(false)
  const [confirmArchive, setConfirmArchive] = useState(false)
  const [dirty, setDirty] = useState(false)
  const [moving, setMoving] = useState(false)
  const [togglingEdited, setTogglingEdited] = useState(false)
  const busy = saving || photosBusy || moving || togglingEdited
  const navigate = useNavigate()
  const location = useLocation()
  const leaveProduct = useCallback(() => {
    const fromProductList = Boolean((location.state as { fromProductList?: boolean } | null)?.fromProductList)
    const historyIdx = typeof window.history.state?.idx === 'number' ? window.history.state.idx : 0
    if (!fromProductList && historyIdx > 0) {
      navigate(-1)
      return
    }
    navigate({ pathname: '/catalog/products', search: location.search }, { replace: true })
  }, [location.search, location.state, navigate])
  const { opened, close: closeModal, onExitTransitionEnd } = useRouteModal(leaveProduct)
  const readOnly = Boolean(product.data?.isArchived) || !can(PermissionKeys.Catalog.EditProducts)

  const data = useMemo(() => (product.data?.id === id ? withUniqueImages(product.data) : undefined), [id, product.data])
  const name = data ? productName({ displayName: data.displayName, name: data.navkolo.name }) : 'Товар'
  useOverlayDocumentTitle(data ? (name || data.navkolo.sku || 'Товар') : 'Товар')

  function saved(next: Product) {
    product.setData(next)
    setFormKey(next.updatedAt)
  }

  async function toggleEdited(edited: boolean) {
    if (!data || togglingEdited || readOnly) return
    setTogglingEdited(true)
    try {
      const result = await withCsrf((headers) => setProductEdited(headers, data.id, edited))
      if (result.data) {
        product.setData(result.data)
        notifySuccess(edited ? 'Товар позначено як відредагований.' : 'Позначку редагування знято — товар повернуто в чергу.')
      } else {
        notifyError(problemMessage(result.error, 'Не вдалося оновити статус редагування.'))
      }
    } catch {
      notifyError('Не вдалося зв’язатися з сервером.')
    } finally {
      setTogglingEdited(false)
    }
  }

  async function changeArchive() {
    if (!data || moving || dirty) return
    setMoving(true)
    try {
      const result = await withCsrf(headers => setProductArchive(headers, data.id, !data.isArchived))
      if (result.response.ok) {
        setConfirmArchive(false)
        notifySuccess(data.isArchived ? 'Товар відновлено. Він прихований на вітрині.' : 'Товар перенесено в архів.')
        product.reload()
      } else notifyError(problemMessage(result.error, 'Не вдалося змінити стан товару.'))
    } catch {
      notifyError('Не вдалося зв’язатися з сервером.')
    } finally {
      setMoving(false)
    }
  }

  return (
    <>
      <ProductsPage />
      <CatalogEditorModal icon={IconPackage} title={name} className="product-editor-modal" size="wide" opened={opened} dirty={dirty}
        closeOnEscape={!busy && !confirmArchive && !viewingPhoto} closeOnClickOutside={!busy && !confirmArchive && !viewingPhoto}
        onClose={() => { if (!busy) closeModal() }}
        onExitTransitionEnd={onExitTransitionEnd}
        footer={data && (
          <Group gap="xs" w="100%" justify="space-between">
            {can(PermissionKeys.Catalog.ViewHistory) && can(PermissionKeys.Accounting.View) && (
              <Button variant="default" disabled={dirty || busy} leftSection={<IconHistory size={16} />}
                onClick={() => navigate('/warehouse/product-history?' + new URLSearchParams({ account: 'polivalko-native', productRef: data.id }),
                  { state: { backTo: location.pathname + location.search, backLabel: 'Картка товару' } })}>
                Історія
              </Button>
            )}
            <Can permission={PermissionKeys.Catalog.EditProducts}>
              <Button variant="subtle" color="gray" disabled={dirty || busy} onClick={() => setConfirmArchive(true)} leftSection={<IconArchive size={16} />}>
                {data.isArchived ? 'Відновити з архіву' : 'До архіву'}
              </Button>
            </Can>
            {!readOnly && (
              <Button type="submit" form={FORM_ID} loading={saving} disabled={photosBusy || moving} leftSection={<IconDeviceFloppy size={16} />}>
                Зберегти товар
              </Button>
            )}
          </Group>
        )}
      >

      {!data || !dictionariesSettled ? (
        !data && (product.status === 'error' || product.status === 'forbidden') ? (
          <PageState
            kind={product.status}
            title={product.problem?.status === 404 ? 'Товар не знайдено' : undefined}
            description={problemMessage(product.problem, 'Не вдалося завантажити товар.')}
            onRetry={product.problem?.status === 404 ? undefined : product.reload}
            action={
              <Button component={Link} to="/catalog/products" variant="subtle" size="sm">
                До списку товарів
              </Button>
            }
          />
        ) : (
          <PageState kind="loading" />
        )
      ) : (
        <div className="catalog-editor">
          {data.isArchived ? <Alert color="gray">Товар в архіві.</Alert> : readOnly ? (
            <Alert className="catalog-editor-notice" color="gray" variant="light" icon={<IconLock size={18} />}>
              Лише перегляд: недостатньо прав для редагування товару.
            </Alert>
          ) : null}
          {!data.isArchived ? (
            <div className={`catalog-edit-status-bar${data.editedAt ? ' is-edited' : ''}`}>
              <div className="catalog-edit-status-info">
                {data.editedAt ? (
                  <>
                    <IconCircleCheck size={13} stroke={2} aria-hidden="true" />
                    <span>
                      <b>Відредаговано</b> · {formatDateTime(data.editedAt)}
                      {data.editedBy ? ` · ${data.editedBy}` : ''}
                    </span>
                  </>
                ) : (
                  <>
                    <IconEditOff size={13} stroke={1.8} aria-hidden="true" />
                    <span>
                      <b>Не редагувався</b> · позначиться після збереження
                    </span>
                  </>
                )}
              </div>
              {!readOnly ? (
                data.editedAt ? (
                  <Button
                    size="compact-xs"
                    variant="subtle"
                    color="gray"
                    className="catalog-edit-status-btn"
                    leftSection={<IconEditOff size={12} />}
                    loading={togglingEdited}
                    disabled={saving || photosBusy || moving}
                    onClick={() => void toggleEdited(false)}
                  >
                    Зняти позначку
                  </Button>
                ) : (
                  <Button
                    size="compact-xs"
                    variant="default"
                    className="catalog-edit-status-btn"
                    leftSection={<IconCheck size={12} />}
                    loading={togglingEdited}
                    disabled={saving || photosBusy || moving}
                    onClick={() => void toggleEdited(true)}
                  >
                    Позначити відредагованим
                  </Button>
                )
              ) : null}
            </div>
          ) : null}
          <ProductEditorNavkolo
            key={data.id}
            product={data}
            canUpdatePrice={!data.isArchived && (can(PermissionKeys.Catalog.AdjustPrices) || can(PermissionKeys.Catalog.RunImport))}
            priceLoading={product.isFetching || busy}
            onReload={product.reload}
            onPriceSaved={product.setData}
          />
          <ProductEditorForm
            key={`${data.id}:${formKey}`}
            formId={FORM_ID}
            product={data}
            categories={categories}
            categoryMeta={categoryMeta}
            brands={brands}
            labels={labels}
            readOnly={readOnly}
            disabled={photosBusy || moving}
            onDirty={setDirty}
            onBusy={setSaving}
            onSaved={saved}
            gallery={<ProductEditorImages product={data} viewing={viewingPhoto} onViewingChange={setViewingPhoto} readOnly={readOnly}
              disabled={saving || moving} onBusy={setPhotosBusy} onChange={product.setData} />}
          />
        </div>
      )}
      </CatalogEditorModal>
      <ConfirmDialog opened={confirmArchive} busy={moving} title={data?.isArchived ? "Відновити товар?" : "Перенести товар до архіву?"}
        message={data?.isArchived ? "Товар повернеться до каталогу прихованим. Його можна буде показати на вітрині." : "Товар зникне з продажу. Історія замовлень і складські документи збережуться."}
        confirmLabel={data?.isArchived ? "Відновити" : "До архіву"} onClose={() => { if (!moving) setConfirmArchive(false) }} onConfirm={() => void changeArchive()} />
    </>
  )
}
