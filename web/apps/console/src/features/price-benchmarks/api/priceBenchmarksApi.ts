import { api, apiFetch } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import type { ApiResult } from '@/shared/api/useApiQuery'
import type {
  AdjustUpstreamPriceChange,
  BulkLinkItemRequest,
  BulkLinkResultDto,
  CompetitorCellDto,
  DiscoverMatchesRequest,
  DiscoveredCatalogMatchDto,
  ParsedOfferPreviewDto,
  ParsePreviewRequest,
  PriceBenchmarkMatrixDto,
  PriceBenchmarkSiteDto,
  PriceBenchmarkWorkspaceDetailDto,
  PriceBenchmarkWorkspaceSummaryDto,
  RefreshPriceBenchmarksRequest,
  RefreshPriceBenchmarksResultDto,
  UpsertCompetitorLinkRequest,
  UpsertPriceBenchmarkSiteRequest,
  UpsertPriceBenchmarkWorkspaceRequest,
} from './types'

const BASE_PATH = '/api/v1/console/price-benchmarks'

async function requestJson<T>(path: string, init?: RequestInit): Promise<ApiResult<T>> {
  const response = await apiFetch(`${BASE_PATH}${path}`, init)
  if (response.status === 204) {
    return { response, data: undefined as T }
  }
  const body = await response.json().catch(() => undefined)
  return response.ok
    ? { response, data: body as T }
    : { response, error: body }
}

function mutateJson<T>(path: string, method: 'POST' | 'PUT' | 'DELETE', body?: unknown): Promise<ApiResult<T>> {
  return withCsrf((headers) =>
    requestJson<T>(path, {
      method,
      headers: body !== undefined ? { ...headers, 'Content-Type': 'application/json' } : headers,
      body: body !== undefined ? JSON.stringify(body) : undefined,
    }),
  )
}

export function getBenchmarkSites() {
  return requestJson<{ items: PriceBenchmarkSiteDto[] }>('/sites', { cache: 'no-store' })
}

export function saveBenchmarkSite(siteId: string | null, body: UpsertPriceBenchmarkSiteRequest) {
  return siteId
    ? mutateJson<PriceBenchmarkSiteDto>(`/sites/${encodeURIComponent(siteId)}`, 'PUT', body)
    : mutateJson<PriceBenchmarkSiteDto>('/sites', 'POST', body)
}

export function deleteBenchmarkSite(siteId: string) {
  return mutateJson<void>(`/sites/${encodeURIComponent(siteId)}`, 'DELETE')
}

export function previewOfferParse(body: ParsePreviewRequest) {
  return mutateJson<ParsedOfferPreviewDto>('/parse-preview', 'POST', body)
}

export function getBenchmarkWorkspaces() {
  return requestJson<{ items: PriceBenchmarkWorkspaceSummaryDto[] }>('/workspaces', { cache: 'no-store' })
}

export function getBenchmarkWorkspace(workspaceId: string) {
  return requestJson<PriceBenchmarkWorkspaceDetailDto>(`/workspaces/${encodeURIComponent(workspaceId)}`, {
    cache: 'no-store',
  })
}

export function saveBenchmarkWorkspace(workspaceId: string | null, body: UpsertPriceBenchmarkWorkspaceRequest) {
  return workspaceId
    ? mutateJson<PriceBenchmarkWorkspaceDetailDto>(`/workspaces/${encodeURIComponent(workspaceId)}`, 'PUT', body)
    : mutateJson<PriceBenchmarkWorkspaceDetailDto>('/workspaces', 'POST', body)
}

export function deleteBenchmarkWorkspace(workspaceId: string) {
  return mutateJson<void>(`/workspaces/${encodeURIComponent(workspaceId)}`, 'DELETE')
}

export function getBenchmarkMatrix(workspaceId: string, params?: { search?: string; onlyLinked?: boolean }) {
  const qs = new URLSearchParams()
  if (params?.search?.trim()) qs.set('search', params.search.trim())
  if (params?.onlyLinked) qs.set('onlyLinked', 'true')
  const suffix = qs.toString() ? `?${qs.toString()}` : ''
  return requestJson<PriceBenchmarkMatrixDto>(`/workspaces/${encodeURIComponent(workspaceId)}/matrix${suffix}`, {
    cache: 'no-store',
  })
}

export function upsertCompetitorLink(body: UpsertCompetitorLinkRequest) {
  return mutateJson<CompetitorCellDto>('/links', 'PUT', body)
}

export function deleteCompetitorLink(linkId: string) {
  return mutateJson<void>(`/links/${encodeURIComponent(linkId)}`, 'DELETE')
}

export function refreshBenchmarkPrices(body: RefreshPriceBenchmarksRequest) {
  return mutateJson<RefreshPriceBenchmarksResultDto>('/refresh', 'POST', body)
}

export function discoverCompetitorMatches(body: DiscoverMatchesRequest) {
  return mutateJson<{ items: DiscoveredCatalogMatchDto[] }>('/discover-matches', 'POST', body)
}

export function saveBulkCompetitorLinks(items: BulkLinkItemRequest[]) {
  return mutateJson<BulkLinkResultDto>('/links/bulk', 'POST', { items })
}

export function getCatalogCategories() {
  return api.GET('/api/v1/console/catalog/categories')
}

export function getCatalogBrands() {
  return api.GET('/api/v1/console/catalog/brands')
}

export function searchCatalogProducts(q: string, signal?: AbortSignal) {
  return api.GET('/api/v1/console/catalog/products', {
    params: {
      query: {
        q: q.trim() || undefined,
        page: 1,
        pageSize: 30,
        archived: false,
      },
    },
    signal,
  })
}

export function applyUpstreamPriceChanges(changes: AdjustUpstreamPriceChange[]) {
  return withCsrf((headers) =>
    api.POST('/api/v1/console/catalog/products/price', {
      headers,
      body: { changes },
    }),
  )
}
