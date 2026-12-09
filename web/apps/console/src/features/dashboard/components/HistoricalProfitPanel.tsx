import { Button, CloseButton, Pagination, Select, TextInput } from '@mantine/core'
import { IconArrowLeft, IconChartPie, IconSearch } from '@tabler/icons-react'
import { useCallback, useState } from 'react'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { dateRange, formatAmount, formatPrice } from '@/shared/lib/salesFormat'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { getProductProfit, type DocumentSales } from '../api/dashboardApi'
import { DashboardState } from './DashboardSkeleton'

type Product = DocumentSales['products'][number]

const percent = new Intl.NumberFormat('uk-UA', { style: 'percent', maximumFractionDigits: 2 })
const share = (n: number | null) => {
  if (n == null) return '—'
  if (n !== 0 && Math.abs(n) < 0.0001) return n > 0 ? '< 0,01 %' : 'між −0,01 % і 0 %'
  return percent.format(n)
}

const SORT_OPTIONS = [
  { value: 'profit', label: 'Найбільший прибуток' },
  { value: 'lowest', label: 'Найменший прибуток' },
  { value: 'margin', label: 'Найвища маржа' },
  { value: 'sales', label: 'Найбільший оборот' },
]

export function HistoricalProfit({ picked, clear }: { picked: Product | null; clear: () => void }) {
  const [page, setPage] = useState(1)
  const [sort, setSort] = useState('profit')
  const [committedSearch, setCommittedSearch] = useState('')
  const handleCommitSearch = useCallback((next: string) => {
    setCommittedSearch(next.trim())
    setPage(1)
  }, [])
  const search = useDebouncedSearch(committedSearch, handleCommitSearch, 300)

  const params = new URLSearchParams({ page: String(page), sort, search: committedSearch })
  if (picked?.code) {
    params.set('code', picked.code)
    params.set('account', picked.account)
  }
  const query = useApiQuery('product-profit?' + params, (signal) => getProductProfit(params, signal), { keepPrevious: true, staleTime: 120_000 })
  const report = query.data
  const totals = report?.available && (
    <section className="dash-profit-totals">
      <header>
        <h3>Підсумки архівного звіту про прибуток</h3>
        <span>{dateRange(report.start, report.through)}</span>
      </header>
      <dl>
        <div><dt>Оборот</dt><dd>{formatPrice(report.net)}</dd></div>
        <div><dt>Валовий прибуток</dt><dd>{formatPrice(report.profit)}</dd></div>
        <div><dt>Товарів</dt><dd>{formatAmount(report.total)}</dd></div>
        <div><dt>Збиткових товарів</dt><dd>{formatAmount(report.lossCount)}</dd></div>
      </dl>
    </section>
  )
  return (
    <>
      {picked && (
        <header className="dash-profit-product-head">
          <div>
            <h3>{picked.name}</h3>
            <small>Код {picked.code}</small>
          </div>
          <Button size="xs" radius="xl" variant="default" leftSection={<IconArrowLeft size={14} />} onClick={clear}>
            Усі товари
          </Button>
        </header>
      )}
      {!picked && (
        <div className="dash-product-tools">
          <TextInput
            size="sm"
            radius="xl"
            leftSection={<IconSearch size={16} />}
            rightSection={search.text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={search.clear} /> : null}
            aria-label="Пошук у звіті про прибуток"
            placeholder="Назва або код"
            maxLength={160}
            value={search.text}
            onChange={(e) => search.changeText(e.currentTarget.value)}
            onKeyDown={(e) => { if (e.key === 'Enter') search.flush() }}
          />
          <Select
            size="sm"
            radius="xl"
            aria-label="Сортування товарів у звіті"
            allowDeselect={false}
            value={sort}
            data={SORT_OPTIONS}
            onChange={(v) => { search.flush(); setSort(v ?? 'profit'); setPage(1) }}
          />
        </div>
      )}
      {query.status !== 'ready' ? (
        <DashboardState kind={query.status} onRetry={query.reload} />
      ) : !report?.available ? (
        <p className="dash-rank-empty">Історичний звіт про валовий прибуток ще недоступний.</p>
      ) : (
        <>
          {!picked && totals}
          {report.rows.length > 0 && (
            <ol className="dash-profit-rows" data-selected={picked ? true : undefined}>
              {report.rows.map((p, i) => (
                <li key={p.code}>
                  {!picked && (
                    <div className="dash-profit-identity">
                      <span className="dash-invoice-count">{(page - 1) * 25 + i + 1}</span>
                      <div>
                        <strong>{p.name}</strong>
                        <small>Код {p.code}</small>
                      </div>
                    </div>
                  )}
                  <div className="dash-profit-amount">
                    <span>Валовий прибуток</span>
                    <strong data-loss={p.profit < 0 || undefined}>{formatPrice(p.profit)}</strong>
                  </div>
                  <dl className="dash-finance-chips">
                    <div className="dash-revenue-chip"><dt>Оборот</dt><dd>{formatPrice(p.net)}</dd></div>
                    <div><dt>Собівартість</dt><dd>{formatPrice(p.cost)}</dd></div>
                    <div data-margin={p.margin ? (p.margin > 0 ? 'positive' : 'negative') : undefined}>
                      <dt>Маржа</dt><dd>{share(p.margin)}</dd>
                    </div>
                    <div className="dash-turnover-share-chip">
                      <dt><IconChartPie size={13} aria-hidden="true" />Частка обороту</dt>
                      <dd>{share(p.share)}</dd>
                    </div>
                  </dl>
                </li>
              ))}
            </ol>
          )}
          {report.matches === 0 && (
            <p className="dash-rank-empty">
              {picked ? 'Цього товару немає в архівному звіті про прибуток за цей період.' : 'За пошуком товарів немає.'}
            </p>
          )}
          {picked && totals}
          {report.matches > 25 && (
            <div className="dash-product-tools">
              <Pagination size="sm" siblings={0} total={Math.ceil(report.matches / 25)} value={page} onChange={setPage} />
            </div>
          )}
        </>
      )}
    </>
  )
}
