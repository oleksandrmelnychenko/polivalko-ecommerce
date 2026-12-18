import { Button, CloseButton, Group, SegmentedControl, Text, TextInput } from '@mantine/core'
import { IconFileImport, IconHistory, IconRefresh, IconSearch } from '@tabler/icons-react'
import { searchRecords } from '@polivalko/shared/lib/searchEngine'
import { useMemo, useState } from 'react'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PERMISSION_LABELS, PermissionKeys } from '@/shared/auth/permissionKeys'
import { siteUrl } from '@/shared/lib/siteUrl'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { getImportRuns, type ImportRun } from '../api/catalogApi'
import { ImportRunReport, ImportRunsTable } from '../components/ImportRunReport'
import { StockImportForm } from '../components/StockImportForm'
import { ProductCardFile } from '../components/ProductCardFile'
import { CatalogImportForm } from '../components/CatalogImportForm'
import '../components/catalog.css'
import '../components/catalog-import.css'

export function ImportPage() {
  const { can } = usePermissions()
  const canViewRuns = can(PermissionKeys.Integration.ViewStatus)
  const canImportStock = can(PermissionKeys.Catalog.ViewProducts) && can(PermissionKeys.Catalog.RunImport)
  const runs = useApiQuery('catalog-import-runs', () => getImportRuns(), { enabled: canViewRuns })
  const [mode, setMode] = useState('catalog')
  const [result, setResult] = useState<ImportRun | null>(null)
  const [runQuery, setRunQuery] = useState('')
  const [runStatus, setRunStatus] = useState<'all' | 'ok' | 'issues'>('all')

  const filteredRuns = useMemo(() => {
    const allRuns = runs.data ?? []
    const byStatus =
      runStatus === 'ok'
        ? allRuns.filter((run) => run.status === 'succeeded')
        : runStatus === 'issues'
          ? allRuns.filter((run) => run.status === 'partiallySucceeded' || run.status === 'failed' || run.errorCount > 0)
          : allRuns
    if (!runQuery.trim()) return byStatus
    return searchRecords(byStatus, runQuery, {
      fields: [
        { name: 'summary', weight: 10, value: (run) => run.summary },
        { name: 'startedBy', weight: 6, value: (run) => run.startedBy },
        { name: 'status', weight: 4, value: (run) => run.status },
        { name: 'errors', weight: 5, value: (run) => run.errors.flatMap((e) => [e.item ?? '', e.message]) },
      ],
    }).map((hit) => hit.item)
  }, [runQuery, runStatus, runs.data])

  return (
    <>
      <PageHeader title="Імпорт товарів" />
      <div className="import-page">
        {canImportStock ? (
          <>
            <SegmentedControl size="sm" radius="sm" value={mode} onChange={value => { setMode(value); setResult(null) }}
              data={[{ value: 'catalog', label: 'Товари' }, { value: 'stock', label: 'Залишки' }, ...(can(PermissionKeys.Catalog.EditProducts) ? [{ value: 'cards', label: 'Картки JSON' }] : [])]} />
            {mode === 'cards' && can(PermissionKeys.Catalog.EditProducts) ? <ProductCardFile /> : mode === 'stock' ? <StockImportForm /> : (
              <CatalogImportForm
                canLink={can(PermissionKeys.Accounting.View) && can(PermissionKeys.Accounting.Edit) && can(PermissionKeys.Analytics.ViewProducts)}
                onResult={run => { setResult(run); if (run && canViewRuns) runs.reload() }}
              />
            )}
          </>
        ) : (
          <Text size="sm">Для перевірки файлу потрібне право на перегляд товарів.</Text>
        )}

        {result ? (
          <section className="catalog-card catalog-import-result" aria-label="Результат імпорту">
            <h2 className="import-heading"><IconFileImport aria-hidden="true" />Результат імпорту</h2>
            <ImportRunReport run={result} open />
            <a className="catalog-link" href={siteUrl('/catalog')} target="_blank" rel="noopener">
              Відкрити каталог магазину
            </a>
          </section>
        ) : null}

        {mode !== 'cards' && <section className="catalog-card catalog-runs" aria-labelledby="runs-title">
          <div className="catalog-card-head import-runs-head">
            <h2 id="runs-title" className="import-heading">
              <IconHistory aria-hidden="true" />Попередні імпорти
            </h2>
            <Group gap="xs" wrap="wrap" align="center" className="import-runs-controls">
              {canViewRuns && (runs.data ?? []).length > 3 ? (
                <>
                  <TextInput
                    size="xs"
                    radius="xl"
                    className="import-runs-search"
                    aria-label="Пошук у попередніх імпортах"
                    placeholder="Файл, автор або текст помилки…"
                    leftSection={<IconSearch size={14} stroke={1.7} />}
                    rightSection={
                      runQuery ? (
                        <CloseButton size="xs" aria-label="Очистити пошук" onClick={() => setRunQuery('')} />
                      ) : null
                    }
                    value={runQuery}
                    onChange={(event) => setRunQuery(event.currentTarget.value)}
                  />
                  <SegmentedControl
                    size="xs"
                    radius="xl"
                    value={runStatus}
                    onChange={(value) => setRunStatus(value as 'all' | 'ok' | 'issues')}
                    data={[
                      { value: 'all', label: 'Усі' },
                      { value: 'ok', label: 'Успішні' },
                      { value: 'issues', label: 'З помилками' },
                    ]}
                  />
                </>
              ) : null}
              {canViewRuns ? (
                <Button size="xs" variant="subtle" color="gray" leftSection={<IconRefresh size={14} />} loading={runs.isFetching} onClick={runs.reload}>
                  Оновити
                </Button>
              ) : null}
            </Group>
          </div>
          {!canViewRuns ? (
            <Text size="sm" c="dimmed">
              Історія імпортів доступна з правом «{PERMISSION_LABELS[PermissionKeys.Integration.ViewStatus]}».
            </Text>
          ) : runs.status === 'loading' ? (
            <PageState kind="loading" />
          ) : runs.status === 'error' || runs.status === 'forbidden' ? (
            <PageState kind={runs.status} description={problemMessage(runs.problem, 'Не вдалося завантажити історію імпортів.')} onRetry={runs.reload} />
          ) : (runs.data ?? []).length === 0 ? (
            <Text size="sm" c="dimmed">
              Імпортів ще не було.
            </Text>
          ) : filteredRuns.length === 0 ? (
            <Text size="sm" c="dimmed">
              За вашим фільтром імпортів не знайдено.
            </Text>
          ) : (
            <ImportRunsTable runs={filteredRuns} />
          )}
        </section>}
      </div>
    </>
  )
}
