import { Button } from '@mantine/core'
import type { ReactNode } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { readBusiness } from '../api/businessAnalytics'

type Years = { invoices: number[]; markets: number[] }

export function ReportYears({ report, fallbackHeader, children }: {
  report: keyof Years
  fallbackHeader?: ReactNode
  children: (year: number, years: number[]) => ReactNode
}) {
  const [params] = useSearchParams()
  const query = useApiQuery(
    'business-sales-years',
    (signal) => readBusiness<Years>('documents', 'analysis=years', signal),
    { staleTime: 300_000 },
  )
  const years = query.data?.[report]
  if (query.status === 'error' || query.status === 'forbidden' || (query.data && !Array.isArray(years))) {
    return <>{fallbackHeader}<p role="alert">{query.problem?.title ?? 'Не вдалося завантажити роки продажів.'}{' '}
      <Button size="xs" variant="default" onClick={query.reload}>Повторити</Button></p></>
  }
  if (!years) return <>{fallbackHeader}<p role="status">Завантажуємо роки продажів…</p></>
  if (!years.length) return <>{fallbackHeader}<p role="status">{report === 'invoices'
    ? 'Ще немає проведених документів продажу.' : 'Ще немає років із продажами.'}</p></>
  const requested = Number(params.get('year'))
  const year = years.includes(requested) ? requested : years[0]
  return <>{children(year, years)}</>
}
