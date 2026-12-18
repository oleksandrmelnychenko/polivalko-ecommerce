import { Text } from '@mantine/core'
import type { PosXReport } from './posApi'
import { formatPosDateTime, formatPosMoney, reportCashAdjustment } from './posPrint'

type ReportProps = {
  report: PosXReport
  period: 'day' | 'shared' | 'shift' | 'closed'
}

export function PosReportSheet({ report, period }: ReportProps) {
  const cashAdjustment = reportCashAdjustment(report)
  const movement = report.cashMovementOnly
  const opening = report.openingCashUnknown ? '—' : `${formatPosMoney(report.openingCash)} ₴`
  const cashLabel = period === 'day' ? 'Готівкою за день' : period === 'shared' ? 'Готівкою за період' : 'Готівкою за зміну'
  const openingLabel = period === 'day' ? 'Готівка на початок дня' : period === 'shared' ? 'Готівка на початок періоду' : 'Готівка на початку зміни'
  const cashResult = movement ? 'Чистий рух готівки' : period === 'closed' ? 'Очікувано в касі' : 'Має бути в касі'

  return (
    <div className="pos-x-report-sheet">
      <div className="pos-x-report-head">
        <div>
          <Text fw={700} size="sm">{report.organization}</Text>
          <Text size="xs" c="dimmed">{period === 'closed' ? 'Звіт на момент закриття' : report.scopeLabel}{report.store ? ` · ${report.store}` : ''}</Text>
        </div>
        <Text size="xs" c="dimmed">Сформовано: {formatPosDateTime(null, report.generatedAt)}</Text>
      </div>

      {movement ? (
        <div className="pos-cash-basis-note">
          Початковий залишок невідомий. Показано рух коштів за період без залишку в касі.
        </div>
      ) : report.openingCashUnknown ? (
        <div className="pos-cash-basis-note">Зміну відкрито протягом періоду. Залишок розраховано від суми при відкритті.</div>
      ) : null}
      <div className="pos-x-kpi-grid">
        <div className="pos-x-kpi">
          <span>{cashLabel}</span>
          <strong>{formatPosMoney(report.netCashReceipts)} ₴</strong>
        </div>
        <div className="pos-x-kpi">
          <span>Карткою</span>
          <strong>{formatPosMoney(report.netCardReceipts)} ₴</strong>
        </div>
        <div className="pos-x-kpi">
          <span>Продажі в борг</span>
          <strong>{formatPosMoney(report.salesDebt)} ₴</strong>
        </div>
        <div className="pos-x-kpi is-highlight">
          <span>{cashResult}</span>
          <strong>{formatPosMoney(report.expectedCashInDrawer)} ₴</strong>
        </div>
      </div>

      <div className="pos-x-table">
        <div className="pos-x-row is-head"><span>Операція</span><span>Готівка</span><span>Картка</span><span>Разом</span></div>
        <div className="pos-x-row">
          <span>{openingLabel}</span>
          <strong>{opening}</strong>
          <span>—</span>
          <strong>{opening}</strong>
        </div>
        <div className="pos-x-row">
          <span>Продажі ({report.salesCount} чек.)</span>
          <span>{formatPosMoney(report.salesCash)} ₴</span>
          <span>{formatPosMoney(report.salesCard)} ₴</span>
          <strong>{formatPosMoney(report.salesTotal)} ₴</strong>
        </div>
        {report.salesCertificate > 0 ? (
          <div className="pos-x-row is-sub">
            <span>↳ з них сертифікатами</span>
            <span>—</span>
            <span>—</span>
            <span>{formatPosMoney(report.salesCertificate)} ₴</span>
          </div>
        ) : null}
        {report.salesDebt > 0 ? (
          <div className="pos-x-row is-sub">
            <span>↳ з них у борг</span>
            <span>—</span>
            <span>—</span>
            <span>{formatPosMoney(report.salesDebt)} ₴</span>
          </div>
        ) : null}
        {report.discountsTotal > 0 ? (
          <div className="pos-x-row is-sub">
            <span>↳ знижки клієнтам</span>
            <span>—</span>
            <span>—</span>
            <span>−{formatPosMoney(report.discountsTotal)} ₴</span>
          </div>
        ) : null}
        <div className="pos-x-row">
          <span>Повернення ({report.returnsCount})</span>
          <span>−{formatPosMoney(report.returnsCash)} ₴</span>
          <span>−{formatPosMoney(report.returnsCard)} ₴</span>
          <strong>−{formatPosMoney(report.returnsTotal)} ₴</strong>
        </div>
        <div className="pos-x-row">
          <span>Оплата боргів ({report.debtRepaymentsCount})</span>
          <span>+{formatPosMoney(report.debtRepaymentsCash)} ₴</span>
          <span>+{formatPosMoney(report.debtRepaymentsCard)} ₴</span>
          <strong>+{formatPosMoney(report.debtRepaymentsTotal)} ₴</strong>
        </div>
        <div className="pos-x-row">
          <span>Продаж сертифікатів ({report.certificateSalesCount})</span>
          <span>+{formatPosMoney(report.certificateSalesCash)} ₴</span>
          <span>+{formatPosMoney(report.certificateSalesCard)} ₴</span>
          <strong>+{formatPosMoney(report.certificateSalesTotal)} ₴</strong>
        </div>
        <div className="pos-x-row">
          <span>Додали в касу ({report.cashInCount})</span>
          <span>+{formatPosMoney(report.cashInTotal)} ₴</span>
          <span>—</span>
          <strong>+{formatPosMoney(report.cashInTotal)} ₴</strong>
        </div>
        <div className="pos-x-row">
          <span>Забрали з каси ({report.cashOutCount})</span>
          <span>−{formatPosMoney(report.cashOutTotal)} ₴</span>
          <span>—</span>
          <strong>−{formatPosMoney(report.cashOutTotal)} ₴</strong>
        </div>
        {cashAdjustment !== 0 ? (
          <div className="pos-x-row">
            <span>Коригування при відкритті зміни</span>
            <span>{formatPosMoney(cashAdjustment)} ₴</span>
            <span>—</span>
            <strong>{formatPosMoney(cashAdjustment)} ₴</strong>
          </div>
        ) : null}
        <div className="pos-x-row is-total">
          <span>{movement ? 'ЧИСТИЙ РУХ' : 'ПІДСУМОК КАСИ'}</span>
          <strong>{formatPosMoney(report.expectedCashInDrawer)} ₴</strong>
          <strong>{formatPosMoney(report.netCardReceipts)} ₴</strong>
          <strong>{formatPosMoney(report.expectedCashInDrawer + report.netCardReceipts)} ₴</strong>
        </div>
      </div>

      {report.importedDebtRepayments?.length ? (
        <details className="pos-shift-ops">
          <summary>Погашення за ордерами DNTrade ({report.importedDebtRepayments.length})</summary>
          {report.importedDebtRepayments.map((op) => (
            <div key={op.id}><span>{op.reason} · {formatPosDateTime(op.day, op.createdAt)}</span>
              <strong>{formatPosMoney(op.amount)} ₴</strong></div>
          ))}
        </details>
      ) : null}

      {period === 'closed' && report.cashOperations.length > 0 ? (
        <details className="pos-shift-ops">
          <summary>Внесення та вилучення ({report.cashOperations.length})</summary>
          {report.cashOperations.map((op) => (
            <div key={op.id}><span>{op.reason} · {formatPosDateTime(op.day, op.createdAt)}</span>
              <strong>{op.kind === 'cash_in' ? '+' : '−'}{formatPosMoney(op.amount)} ₴</strong></div>
          ))}
        </details>
      ) : null}

      {report.checkboxReportText ? (
        <div className="pos-cb-xreport">
          <Text size="xs" fw={700} mb={4}>
            Звіт із фіскальної каси{report.checkboxReportSerial ? ` № ${report.checkboxReportSerial}` : ''}
          </Text>
          <pre>{report.checkboxReportText}</pre>
        </div>
      ) : null}
    </div>
  )
}
