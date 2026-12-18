import type { components, paths } from '@polivalko/shared/api/schema'
import { api, apiFetch } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'
import type { ApiResult } from '@/shared/api/useApiQuery'
import { postForm } from './request'

export type { UploadResult } from './request'

type S = components['schemas']

export type ProductLabelRef = S['ConsoleProductLabelDto']

export type ProductFill = 'missing-photo' | 'missing-description' | 'short-description' | 'missing-attributes' | 'missing-brand' | 'any-missing'

export type ProductAvailabilityMode = 'auto' | 'warehouse_only' | 'force_in_stock' | 'force_out_of_stock'

export const PRODUCT_DELIVERY_OPTIONS = [
  { value: 'standard', label: 'Усі доступні способи' },
  { value: 'no_postomat', label: 'Не для поштомата' },
  { value: 'pickup_only', label: 'Лише самовивіз' },
]

export const PRODUCT_AVAILABILITY_MODE_OPTIONS: { value: ProductAvailabilityMode; label: string }[] = [
  { value: 'auto', label: 'Авто (наш склад + постачальники)' },
  { value: 'warehouse_only', label: 'Тільки власний склад' },
  { value: 'force_in_stock', label: 'Примусово в наявності' },
  { value: 'force_out_of_stock', label: 'Тимчасово немає в наявності' },
]

export function normalizeProductAvailabilityMode(value?: string | null): ProductAvailabilityMode {
  return value === 'warehouse_only' || value === 'force_in_stock' || value === 'force_out_of_stock'
    ? value
    : 'auto'
}

export type ProductSort =
  | 'relevance'
  | 'name_asc'
  | 'name_desc'
  | 'code_asc'
  | 'code_desc'
  | 'sku_asc'
  | 'sku_desc'
  | 'price_asc'
  | 'price_desc'
  | 'stock_asc'
  | 'stock_desc'
  | 'total_stock_asc'
  | 'total_stock_desc'
  | 'updated_desc'
  | 'updated_asc'
  | 'edited_desc'
  | 'edited_asc'
  | 'created_desc'
  | 'created_asc'
  | 'category_asc'
  | 'category_desc'
  | 'visible_asc'
  | 'visible_desc'

export type ProductsQuery = NonNullable<paths['/api/v1/console/catalog/products']['get']['parameters']['query']> & {
  price?: 'zero' | 'sale' | 'below_cost'
  availabilityMode?: ProductAvailabilityMode
  edited?: boolean
  sort?: ProductSort
}
export type ProductRow = S['ConsoleProductListItemDto']
export type Product = S['ConsoleProductDto']
export type ProductImage = S['ConsoleProductImageDto']
export type ProductAttribute = S['ProductAttributeDto']
export type UpdateProductRequest = Omit<S['UpdateProductRequest'], 'expectedStorefront'> & {
  availabilityMode?: ProductAvailabilityMode | null
  expectedStorefront?: (S['ProductStorefrontSnapshot'] & { availabilityMode?: ProductAvailabilityMode | null }) | null
}
export type ConsoleCategory = S['ConsoleCategoryDto']
export type SaveCategoryRequest = S['SaveCategoryRequest']
export type ConsoleCollection = S['ConsoleCollectionDto']
export type SaveCollectionRequest = S['SaveCollectionRequest']
export type ImportRun = S['ImportRunDto']
export type AttributeName = S['AttributeNameDto']

export type ProductCounts = S['ConsoleProductCountsDto']
export type BulkProductsRequest = S['BulkUpdateProductsRequest'] & {
  availabilityMode?: ProductAvailabilityMode | null
}

export function getProducts(query: ProductsQuery, signal?: AbortSignal) {
  return api.GET('/api/v1/console/catalog/products', {
    params: { query: query as NonNullable<paths['/api/v1/console/catalog/products']['get']['parameters']['query']> },
    signal,
  })
}

export function getProductCounts() {
  return api.GET('/api/v1/console/catalog/products/counts')
}

export function createCatalogProduct(headers: CsrfHeaders, body: S['CreateCatalogProductRequest']) {
  return api.POST('/api/v1/console/catalog/products', { headers, body })
}

export function setProductArchive(headers: CsrfHeaders, id: string, archived: boolean) {
  return api.PUT('/api/v1/console/catalog/products/{id}/archive', { params: { path: { id } }, headers, body: { archived } })
}

export type RemovalAction = 'archive' | 'delete'
export type RemovalResult = S['RemoveProductsResult']

export function mergeProducts(headers: CsrfHeaders, primaryId: string, duplicateId: string) {
  return api.POST('/api/v1/console/catalog/products/merge', { headers, body: { primaryId, duplicateId, confirmed: true } })
}

export function removeProducts(headers: CsrfHeaders, action: RemovalAction, productIds: string[]) {
  const options = { headers, body: { productIds } }
  return action === 'archive'
    ? api.POST('/api/v1/console/catalog/products/archive', options)
    : api.POST('/api/v1/console/catalog/products/delete', options)
}

export function bulkUpdateProducts(headers: CsrfHeaders, body: BulkProductsRequest) {
  return api.POST('/api/v1/console/catalog/products/bulk', { headers, body })
}

export function setProductsVisibility(headers: CsrfHeaders, body: S['SetProductsVisibilityRequest']) {
  return api.POST('/api/v1/console/catalog/products/visibility', { headers, body })
}

export async function setProductEdited(
  headers: CsrfHeaders,
  id: string,
  edited: boolean,
): Promise<ApiResult<Product>> {
  const response = await apiFetch(`/api/v1/console/catalog/products/${encodeURIComponent(id)}/edited`, {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify({ edited }),
  })
  return response.ok
    ? { response, data: (await response.json()) as Product }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function setProductsEdited(
  headers: CsrfHeaders,
  productIds: string[],
  edited: boolean,
): Promise<ApiResult<{ updated: number }>> {
  const response = await apiFetch('/api/v1/console/catalog/products/edited', {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify({ productIds, edited }),
  })
  return response.ok
    ? { response, data: (await response.json()) as { updated: number } }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function setProductAvailabilityMode(
  headers: CsrfHeaders,
  id: string,
  availabilityMode: ProductAvailabilityMode,
): Promise<ApiResult<Product>> {
  const response = await apiFetch(`/api/v1/console/catalog/products/${encodeURIComponent(id)}/availability-mode`, {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify({ availabilityMode }),
  })
  return response.ok
    ? { response, data: (await response.json()) as Product }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function setProductsAvailabilityMode(
  headers: CsrfHeaders,
  productIds: string[],
  availabilityMode: ProductAvailabilityMode,
): Promise<ApiResult<{ updated: number }>> {
  const response = await apiFetch('/api/v1/console/catalog/products/availability-mode', {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify({ productIds, availabilityMode }),
  })
  return response.ok
    ? { response, data: (await response.json()) as { updated: number } }
    : { response, error: await response.json().catch(() => undefined) }
}

export function getProduct(id: string, cache?: RequestCache) {
  return api.GET('/api/v1/console/catalog/products/{id}', { params: { path: { id } }, cache })
}

export function adjustProductPrice(headers: CsrfHeaders, change: S['AdjustUpstreamPriceChange']) {
  return api.POST('/api/v1/console/catalog/products/price', { headers, body: { changes: [change] } })
}

export function adjustProductPrices(headers: CsrfHeaders, changes: S['AdjustUpstreamPriceChange'][]) {
  return api.POST('/api/v1/console/catalog/products/price', { headers, body: { changes } })
}

export function adjustProductStock(headers: CsrfHeaders, change: S['AdjustUpstreamStockChange']) {
  return api.POST('/api/v1/console/catalog/products/stock', { headers, body: { changes: [change] } })
}

export function updateProduct(headers: CsrfHeaders, id: string, body: UpdateProductRequest) {
  return api.PUT('/api/v1/console/catalog/products/{id}', {
    params: { path: { id } },
    headers,
    body: body as S['UpdateProductRequest'],
  })
}

export function reorderImages(headers: CsrfHeaders, id: string, images: S['ProductImageOrderItem'][]) {
  return api.PUT('/api/v1/console/catalog/products/{id}/images', { params: { path: { id } }, headers, body: { images } })
}

export function deleteImage(headers: CsrfHeaders, id: string, imageId: string) {
  return api.DELETE('/api/v1/console/catalog/products/{id}/images/{imageId}', { params: { path: { id, imageId } }, headers })
}

export function getAttributeNames(categoryId: string | undefined) {
  return api.GET('/api/v1/console/catalog/attribute-names', { params: { query: { categoryId } } })
}

export function getCategories() {
  return api.GET('/api/v1/console/catalog/categories')
}

export function saveCategory(headers: CsrfHeaders, id: string | null, body: SaveCategoryRequest) {
  return id
    ? api.PUT('/api/v1/console/catalog/categories/{id}', { params: { path: { id } }, headers, body })
    : api.POST('/api/v1/console/catalog/categories', { headers, body })
}

export function deleteCategory(headers: CsrfHeaders, id: string) {
  return api.DELETE('/api/v1/console/catalog/categories/{id}', { params: { path: { id } }, headers })
}

export function getCollections() {
  return api.GET('/api/v1/console/catalog/collections')
}

export function saveCollection(headers: CsrfHeaders, id: string | null, body: SaveCollectionRequest) {
  return id
    ? api.PUT('/api/v1/console/catalog/collections/{id}', { params: { path: { id } }, headers, body })
    : api.POST('/api/v1/console/catalog/collections', { headers, body })
}

export function deleteCollection(headers: CsrfHeaders, id: string) {
  return api.DELETE('/api/v1/console/catalog/collections/{id}', { params: { path: { id } }, headers })
}




export function getImportRuns() {
  return api.GET('/api/v1/console/integration/runs', { params: { query: { job: 'navkolo.import' } } })
}

export function uploadProductImage(id: string, data: FormData) {
  return postForm<Product>(`/api/v1/console/catalog/products/${encodeURIComponent(id)}/images`, data)
}

export type CatalogFilePreview = components['schemas']['CatalogFilePreview']

export function getImportSuppliers() {
  return api.GET('/api/v1/console/integration/navkolo/import/suppliers')
}

export function previewCatalog(data: FormData) {
  return postForm<CatalogFilePreview>('/api/v1/console/integration/navkolo/import/preview', data)
}

export function confirmCatalog(data: FormData) {
  return postForm<ImportRun>('/api/v1/console/integration/navkolo/import/confirm', data)
}
