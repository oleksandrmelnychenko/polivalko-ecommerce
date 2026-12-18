import { Button } from '@mantine/core'
import { IconPrinter, IconReportMoney } from '@tabler/icons-react'
import { useState } from 'react'
import { dateLabel } from '@/shared/lib/salesFormat'
import { DateRangeFilter, type DateRange } from '@/shared/ui/DateRangeFilter'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifyError } from '@/shared/ui/notify'
import { PageState } from '@/shared/ui/PageState'
import { currencyLabel, money, useRegister } from './api'
import type { OrganizationRequisitesRow } from './OrganizationsPage'
import {
  buildReconciliationActParams,
  buildReconciliationPath,
  type PartnerReconciliationResponse,
  type PartnerReconciliationSection,
} from './PartnerDocuments'

const batch = 10

function Statement({ section, print }: { section: PartnerReconciliationSection; print: () => void }) {
  const [limit, setLimit] = useState(batch)
  const { currency, rows } = section
  const heading = (section.organization || 'Без організації') + ' · ' + currencyLabel(currency)
  const amount = (value: string) => money(value, currency)
  const recent = rows.slice(-limit).reverse()
  return (
    <article className="partner-statement">
      <header className="partner-balance-heading">
        <h3>{heading}</h3>
        <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={14} />} onClick={print}>
          Друк акта
        </Button>
      </header>
      <dl className="partner-statement-totals">
        <div><dt>Сальдо на початок</dt><dd>{amount(section.openingBalance)}</dd></div>
        <div><dt>Дебет</dt><dd>{amount(section.totalDebit)}</dd></div>
        <div><dt>Кредит</dt><dd>{amount(section.totalCredit)}</dd></div>
        <div><dt>Сальдо на кінець</dt><dd>{amount(section.closingBalance)}</dd></div>
      </dl>
      {rows.length ? (
        <div className="register-scroll">
          <table aria-label={'Операції · ' + heading}>
            <thead>
              <tr><th>Дата</th><th>Операція</th><th>Дебет</th><th>Кредит</th></tr>
            </thead>
            <tbody>
              {recent.map((entry, index) => (
                <tr key={rows.length - index}>
                  <td>{dateLabel(entry.day)}</td>
                  <td>{entry.title}</td>
                  <td data-label="Дебет" className="register-money">{entry.debit === '0.00' ? '—' : amount(entry.debit)}</td>
                  <td data-label="Кредит" className="register-money">{entry.credit === '0.00' ? '—' : amount(entry.credit)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : <p className="partner-balance-empty">За цей період руху не було.</p>}
      {rows.length > limit && (
        <Button size="compact-xs" variant="default" onClick={() => setLimit(n => n + batch)}>
          Показати ще ({limit} із {rows.length})
        </Button>
      )}
    </article>
  )
}

export function PartnerReconciliation({ id, period, onPeriodChange }: {
  id: string
  period: DateRange
  onPeriodChange: (period: DateRange) => void
}) {
  const path = buildReconciliationPath(id, period.from, period.to)
  const query = useRegister<PartnerReconciliationResponse>(path, true, { keepPrevious: false })
  const reqs = useRegister<OrganizationRequisitesRow[]>('organizations/requisites')
  const report = query.status === 'ready' ? query.data : undefined

  async function print(section: PartnerReconciliationSection) {
    if (!report) return
    try {
      const { printPartnerReconciliationAct } = await import('./printDocuments')
      printPartnerReconciliationAct(buildReconciliationActParams(report, section, reqs.data ?? []))
    } catch {
      notifyError('Не вдалося підготувати акт звірки до друку.')
    }
  }

  return (
    <section className="ledger-card partner-block">
      <header className="partner-balance-heading">
        <h2><MetricLabel icon={IconReportMoney}>Рух за період</MetricLabel></h2>
        <DateRangeFilter {...period} label="Період звірки" hideLabel onChange={onPeriodChange} />
      </header>
      {!report ? (
        <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
      ) : report.sections.length ? report.sections.map(section => (
        <Statement
          key={JSON.stringify([path, section.orgId, section.organization, section.currency])}
          section={section}
          print={() => void print(section)}
        />
      )) : <p className="partner-balance-empty">За цей період немає розрахункових операцій.</p>}
    </section>
  )
}
