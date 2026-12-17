import { Table, Text } from '@mantine/core'
import { IconChevronDown, IconChevronRight } from '@tabler/icons-react'
import { Fragment, useState } from 'react'
import { formatDateTime } from '@polivalko/shared/lib/format'
import { TableChip, type TableChipTone } from '@/shared/ui/TableChip'
import type { ImportRun } from '../api/catalogApi'

const RUN_SUMMARY_RE = /^Файл (.+), рядків: (\d+)\. Нових: (\d+), оновлено: (\d+), без змін: (\d+), помилок: (\d+)(?:\. Прив’язок: (\d+))?(?:\. Пропущено: (\d+))?$/

const RUN_STATUS: Record<string, { label: string; tone: TableChipTone }> = {
  running: { label: 'Виконується', tone: 'document' },
  succeeded: { label: 'Успішно', tone: 'success' },
  partiallySucceeded: { label: 'З помилками', tone: 'warning' },
  failed: { label: 'Не виконано', tone: 'danger' },
}

function RunLine({ run, expandable }: { run: ImportRun; expandable: boolean }) {
  const status = RUN_STATUS[run.status] ?? { label: run.status, tone: 'neutral' as const }
  // Older runs retain only the importer's text summary. Keep other report formats readable as received.
  const report = /^Файл (.+), рядків: (\d+)\. Нових: (\d+), оновлено: (\d+), без змін: (\d+), помилок: (\d+)$/.exec(run.summary ?? '')
  return (
    <>
      <span className="import-run-identity">
        {report && <strong>{report[1]}</strong>}
        <span className="catalog-run-meta"><time dateTime={run.startedAt}>{formatDateTime(run.startedAt)}</time> · {run.startedBy}</span>
      </span>
      <TableChip tone={status.tone} dot value={status.label} />
      {expandable && <IconChevronRight className="catalog-run-chevron" size={16} stroke={1.8} aria-hidden="true" />}
      {report ? (
        <span className="import-run-counts">
          {['Рядків', 'Нових', 'Оновлено', 'Без змін', 'Помилок'].map((label, index) => (
            <span key={label}>{label} <b>{Number(report[index + 2]).toLocaleString('uk-UA')}</b></span>
          ))}
          {Number(report[8]) > 0 && <span>Пропущено <b>{Number(report[8]).toLocaleString('uk-UA')}</b></span>}
          {Number(report[7]) > 0 && <span>Прив’язок <b>{Number(report[7]).toLocaleString('uk-UA')}</b></span>}
        </span>
      ) : run.summary && <span className="catalog-run-text">{run.summary}</span>}
    </>
  )
}

export function ImportRunsTable({ runs }: { runs: ImportRun[] }) {
  const [expanded, setExpanded] = useState<Record<string, boolean>>({})

  return (
    <div className="import-runs-scroll">
      <table className="import-runs-table" aria-label="Попередні імпорти">
        <thead>
          <tr>
            <th>Файл</th>
            <th>Дата</th>
            <th>Автор</th>
            <th className="is-num">Рядків</th>
            <th className="is-num">Нових</th>
            <th className="is-num">Оновлено</th>
            <th className="is-num">Без змін</th>
            <th className="is-num">Помилок</th>
            <th>Статус</th>
          </tr>
        </thead>
        <tbody>
          {runs.map((run) => {
            const status = RUN_STATUS[run.status] ?? { label: run.status, tone: 'neutral' as const }
            const match = RUN_SUMMARY_RE.exec(run.summary ?? '')
            const hasErrors = run.errors.length > 0
            const isOpen = Boolean(expanded[run.id])
            const counts = match
              ? [Number(match[2]), Number(match[3]), Number(match[4]), Number(match[5]), Number(match[6])]
              : null
            return (
              <Fragment key={run.id}>
                <tr
                  className={hasErrors ? 'import-run-row is-expandable' : 'import-run-row'}
                  onClick={hasErrors ? () => setExpanded((prev) => ({ ...prev, [run.id]: !prev[run.id] })) : undefined}
                >
                  <td className="import-run-file">
                    {hasErrors ? (
                      isOpen ? <IconChevronDown size={14} className="import-run-caret" /> : <IconChevronRight size={14} className="import-run-caret" />
                    ) : null}
                    <strong>{match ? match[1] : (run.summary || '—')}</strong>
                    {match && Number(match[8]) > 0 && <Text size="xs" c="dimmed">Пропущено · {match[8]}</Text>}
                    {match && Number(match[7]) > 0 && <Text size="xs" c="dimmed">Прив’язок постачальника · {match[7]}</Text>}
                  </td>
                  <td className="import-run-date">
                    <time dateTime={run.startedAt}>{formatDateTime(run.startedAt)}</time>
                  </td>
                  <td className="import-run-author">{run.startedBy || '—'}</td>
                  {counts ? (
                    counts.map((val, i) => (
                      <td key={i} className="is-num" data-zero={val === 0 || undefined}>
                        {val.toLocaleString('uk-UA')}
                      </td>
                    ))
                  ) : (
                    <>
                      <td className="is-num" data-zero>—</td>
                      <td className="is-num" data-zero>—</td>
                      <td className="is-num" data-zero>—</td>
                      <td className="is-num" data-zero>—</td>
                      <td className="is-num" data-zero={run.errorCount === 0 || undefined}>
                        {run.errorCount.toLocaleString('uk-UA')}
                      </td>
                    </>
                  )}
                  <td className="import-run-status">
                    <TableChip tone={status.tone} dot value={status.label} />
                  </td>
                </tr>
                {hasErrors && isOpen ? (
                  <tr className="import-run-errors-row">
                    <td colSpan={9}>
                      <div className="catalog-run-table">
                        <Table highlightOnHover={false} withTableBorder={false} verticalSpacing={4} fz="xs">
                          <Table.Thead>
                            <Table.Tr>
                              <Table.Th w="34%">Рядок або артикул</Table.Th>
                              <Table.Th>Помилка</Table.Th>
                            </Table.Tr>
                          </Table.Thead>
                          <Table.Tbody>
                            {run.errors.map((error, index) => (
                              <Table.Tr key={index}>
                                <Table.Td className="catalog-code">{error.item ?? 'немає'}</Table.Td>
                                <Table.Td>{error.message}</Table.Td>
                              </Table.Tr>
                            ))}
                          </Table.Tbody>
                        </Table>
                      </div>
                      {run.errorCount > run.errors.length ? (
                        <Text size="xs" c="dimmed" mt={4}>
                          Показано {run.errors.length} з {run.errorCount} помилок.
                        </Text>
                      ) : null}
                    </td>
                  </tr>
                ) : null}
              </Fragment>
            )
          })}
        </tbody>
      </table>
    </div>
  )
}

export function ImportRunReport({ run, open = false }: { run: ImportRun; open?: boolean }) {
  if (run.errors.length === 0) {
    return (
      <div className="catalog-run">
        <div className="catalog-run-summary">
          <RunLine run={run} expandable={false} />
        </div>
      </div>
    )
  }

  return (
    <details className="catalog-run" open={open || undefined}>
      <summary className="catalog-run-summary">
        <RunLine run={run} expandable />
      </summary>
      <div className="catalog-run-body">
        <div className="catalog-run-table">
          <Table highlightOnHover={false} withTableBorder={false} verticalSpacing={6} fz="sm">
            <Table.Thead>
              <Table.Tr>
                <Table.Th w="34%">Рядок або артикул</Table.Th>
                <Table.Th>Помилка</Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {run.errors.map((error, index) => (
                <Table.Tr key={index}>
                  <Table.Td className="catalog-code">{error.item ?? 'немає'}</Table.Td>
                  <Table.Td>{error.message}</Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </div>
        {run.errorCount > run.errors.length ? (
          <Text size="xs" c="dimmed" mt={6}>
            Показано {run.errors.length} з {run.errorCount} помилок.
          </Text>
        ) : null}
      </div>
    </details>
  )
}
