import {
  Alert,
  Button,
  Group,
  Modal,
  NumberInput,
  SegmentedControl,
  Select,
  Stack,
  Switch,
  Text,
  TextInput,
} from '@mantine/core'
import {
  IconArrowDownLeft,
  IconArrowUpRight,
  IconCash,
  IconLock,
  IconLockOpen,
  IconPrinter,
  IconRefresh,
  IconReportMoney,
} from '@tabler/icons-react'
import { useCallback, useEffect, useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  closePosStoreShift,
  createPosCashOperation,
  getPosStoreShift,
  getPosXReport,
  openPosStoreShift,
  retryPosCashOpFiscalize,
  type PosCashOperation,
  type PosRegisterContext,
  type PosStoreShift,
  type PosStoreShiftState,
  type PosXReport,
} from './posApi'
import {
  formatPosDateTime,
  formatPosMoney,
  printCashOperationSlip,
  printXReportReceipt,
} from './posPrint'
import { toPosMoney } from './posNumberInput'

export type ShiftModalTab = 'shift' | 'xreport' | 'cash'

type PosShiftAndCashModalProps = {
  opened: boolean
  initialTab: ShiftModalTab
  orgId: string | null
  storeId: string | null
  register: PosRegisterContext | null
  canManageShift: boolean
  onClose: () => void
  onChanged: () => void
}

const CASH_IN_PRESETS = ['Готівка на решту', 'Поповнення з сейфа', 'Додали готівку в касу']
const CASH_OUT_PRESETS = ['Забрали виручку в сейф', 'Передали власнику', 'Здача готівки в банк', 'Дрібні витрати магазину']

export function PosShiftAndCashModal({
  opened,
  initialTab,
  orgId,
  storeId,
  register,
  canManageShift,
  onClose,
  onChanged,
}: PosShiftAndCashModalProps) {
  const [tab, setTab] = useState<ShiftModalTab>(initialTab)
  const [state, setState] = useState<PosStoreShiftState | null>(null)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')

  // Open shift form
  const [openingCash, setOpeningCash] = useState<number | string>(0)
  const [openingNote, setOpeningNote] = useState('')
  const [openCbShift, setOpenCbShift] = useState(true)
  const [serviceDepositCb, setServiceDepositCb] = useState(false)
  const [shiftBusy, setShiftBusy] = useState(false)

  // Close shift form
  const [closingCash, setClosingCash] = useState<number | string>(0)
  const [closingNote, setClosingNote] = useState('')
  const [closeCbShift, setCloseCbShift] = useState(true)
  const [justClosedShift, setJustClosedShift] = useState<PosStoreShift | null>(null)

  // X-report tab
  const [xReport, setXReport] = useState<PosXReport | null>(null)
  const [xDay, setXDay] = useState('')
  const [xLoading, setXLoading] = useState(false)

  // Cash In/Out tab
  const [cashOpKind, setCashOpKind] = useState<'cash_in' | 'cash_out'>('cash_out')
  const [cashOpAmount, setCashOpAmount] = useState<number | string>('')
  const [cashOpReason, setCashOpReason] = useState('')
  const [cashOpCounterparty, setCashOpCounterparty] = useState<string | null>(null)
  const [cashOpFiscal, setCashOpFiscal] = useState(true)
  const [cashOpBusy, setCashOpBusy] = useState(false)
  const [cashOpError, setCashOpError] = useState('')
  const [lastCashOp, setLastCashOp] = useState<PosCashOperation | null>(null)
  const [retryingOpId, setRetryingOpId] = useState<string | null>(null)

  const loadState = useCallback(async () => {
    if (!orgId || !storeId) return
    setLoading(true)
    setError('')
    try {
      const res = await getPosStoreShift(orgId, storeId, register?.id ?? null)
      if (!res.data) {
        setError(problemMessage(res.error, 'Не вдалося завантажити дані про зміну.'))
        return
      }
      setState(res.data)
      setXReport(res.data.liveReport)
      if (!res.data.currentShift) {
        setOpeningCash(res.data.suggestedOpeningCash)
      } else {
        setClosingCash(res.data.liveReport.expectedCashInDrawer)
      }
    } finally {
      setLoading(false)
    }
  }, [orgId, storeId, register?.id])

  const [prevModalKey, setPrevModalKey] = useState('closed')
  const modalKey = opened ? `open:${initialTab}` : 'closed'
  if (modalKey !== prevModalKey) {
    setPrevModalKey(modalKey)
    if (opened) {
      setTab(initialTab)
      setJustClosedShift(null)
      setLastCashOp(null)
      setCashOpError('')
      setXDay('')
    }
  }

  useEffect(() => {
    if (!opened) return
    const timer = window.setTimeout(() => void loadState(), 0)
    return () => window.clearTimeout(timer)
  }, [opened, loadState])

  const openingCashNum = toPosMoney(openingCash)
  const closingCashNum = toPosMoney(closingCash)

  const handleOpenShift = async () => {
    if (!orgId || !storeId || shiftBusy || !canManageShift) return
    setShiftBusy(true)
    setError('')
    try {
      const res = await withCsrf((headers) =>
        openPosStoreShift(headers, {
          id: crypto.randomUUID(),
          orgId,
          storeId,
          registerId: register?.id ?? null,
          openingCash: openingCashNum,
          openingNote: openingNote.trim() || null,
          openCheckboxShift: openCbShift && Boolean(register?.enabled),
          serviceDepositInCheckbox: serviceDepositCb && openCbShift && Boolean(register?.enabled),
        }),
      )
      if (!res.data) {
        const msg = problemMessage(res.error, 'Не вдалося відкрити зміну.')
        setError(msg)
        notifyError(msg)
        return
      }
      setState(res.data)
      setXReport(res.data.liveReport)
      setClosingCash(res.data.liveReport.expectedCashInDrawer)
      setOpeningNote('')
      setJustClosedShift(null)
      notifySuccess(`Зміну відкрито. Готівки в касі: ${formatPosMoney(openingCashNum)} ₴.`)
      onChanged()
    } finally {
      setShiftBusy(false)
    }
  }

  const handleCloseShift = async () => {
    if (!state?.currentShift || shiftBusy || !canManageShift) return
    setShiftBusy(true)
    setError('')
    try {
      const res = await withCsrf((headers) =>
        closePosStoreShift(headers, {
          shiftId: state.currentShift!.id,
          closingCash: closingCashNum,
          closingNote: closingNote.trim() || null,
          closeCheckboxShift: closeCbShift && Boolean(register?.enabled),
        }),
      )
      if (!res.data) {
        const msg = problemMessage(res.error, 'Не вдалося закрити зміну.')
        setError(msg)
        notifyError(msg)
        return
      }
      setJustClosedShift(res.data)
      setClosingNote('')
      notifySuccess(`Зміну закрито. Готівки в касі: ${formatPosMoney(res.data.closingCash ?? 0)} ₴.`)
      onChanged()
      await loadState()
    } finally {
      setShiftBusy(false)
    }
  }

  const handleLoadXReport = async (includeCheckbox: boolean, overrideDay?: string) => {
    if (!orgId || xLoading) return
    setXLoading(true)
    try {
      const dayVal = overrideDay !== undefined ? overrideDay : xDay
      const res = await getPosXReport({
        orgId,
        storeId,
        registerId: register?.id ?? null,
        day: dayVal || null,
        includeCheckbox,
      })
      if (res.data) {
        setXReport(res.data)
        if (includeCheckbox && res.data.checkboxReportError) {
          notifyError(`Не вдалося отримати звіт із фіскальної каси: ${res.data.checkboxReportError}`)
        } else if (includeCheckbox && res.data.checkboxReportText) {
          notifySuccess('Звіт із фіскальної каси готовий.')
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося завантажити звіт за зміну.'))
      }
    } finally {
      setXLoading(false)
    }
  }

  const handleSubmitCashOp = async () => {
    if (!orgId || !storeId || cashOpBusy || !canManageShift) return
    const amt = toPosMoney(cashOpAmount)
    if (amt <= 0) {
      setCashOpError('Вкажіть суму більшу за 0 грн.')
      return
    }
    if (!cashOpReason.trim()) {
      setCashOpError('Вкажіть причину або коментар.')
      return
    }
    setCashOpBusy(true)
    setCashOpError('')
    try {
      const res = await withCsrf((headers) =>
        createPosCashOperation(headers, {
          id: crypto.randomUUID(),
          orgId,
          storeId,
          registerId: register?.id ?? null,
          kind: cashOpKind,
          amount: amt,
          reason: cashOpReason.trim(),
          cashAccountId: register?.cashAccountId ?? null,
          counterpartyAccountId: cashOpCounterparty || null,
          issueFiscalReceipt: cashOpFiscal && Boolean(register?.enabled),
        }),
      )
      if (!res.data) {
        const msg = problemMessage(res.error, 'Не вдалося зберегти запис про готівку.')
        setCashOpError(msg)
        notifyError(msg)
        return
      }
      setLastCashOp(res.data)
      setCashOpAmount('')
      setCashOpReason('')
      setCashOpCounterparty(null)
      notifySuccess(
        res.data.kind === 'cash_in'
          ? `Додано в касу: +${formatPosMoney(res.data.amount)} ₴.`
          : `Забрано з каси: −${formatPosMoney(res.data.amount)} ₴.`,
      )
      onChanged()
      await loadState()
    } finally {
      setCashOpBusy(false)
    }
  }

  const handleRetryCashOpFiscal = async (id: string) => {
    if (retryingOpId) return
    setRetryingOpId(id)
    try {
      const res = await withCsrf((headers) => retryPosCashOpFiscalize(headers, id))
      if (res.data) {
        if (lastCashOp?.id === id) setLastCashOp(res.data)
        await loadState()
        if (res.data.fiscalCode) notifySuccess(`Електронний чек оформлено: № ${res.data.fiscalCode}`)
        else if (res.data.fiscalError) notifyError(`Не вдалося оформити чек: ${res.data.fiscalError}`)
      }
    } finally {
      setRetryingOpId(null)
    }
  }

  const report = xReport ?? state?.liveReport ?? null
  const currentShift = state?.currentShift ?? null
  const liveDiff = currentShift && report
    ? Math.round((closingCashNum - report.expectedCashInDrawer) * 100) / 100
    : 0

  const counterpartyAccountOptions = (state?.orgAccounts ?? [])
    .filter((a) => a.id !== register?.cashAccountId)
    .map((a) => ({
      value: a.id,
      label: `${a.title} (${a.kind === 'bank' ? 'банк' : 'каса'})`,
    }))

  return (
    <Modal
      opened={opened}
      onClose={onClose}
      title={
        <Group gap="xs">
          <IconReportMoney size={18} />
          <Text fw={700} size="sm">Зміна та готівка в касі</Text>
          {currentShift ? (
            <TableChip dot tone="success" value="Зміна відкрита" />
          ) : (
            <TableChip dot tone="neutral" value="Зміна закрита" />
          )}
        </Group>
      }
      size={tab === 'xreport' ? 'min(680px, 94vw)' : 'min(540px, 94vw)'}
      radius="lg"
      centered
    >
      <Stack gap="xs">
        <SegmentedControl
          fullWidth
          size="xs"
          value={tab}
          onChange={(v) => setTab(v as ShiftModalTab)}
          data={[
            { value: 'shift', label: currentShift ? 'Зміна і закриття' : 'Відкрити зміну' },
            { value: 'xreport', label: 'Підсумок за зміну' },
            { value: 'cash', label: 'Покласти / Забрати' },
          ]}
        />

        {error ? (
          <Alert color="red" variant="light" p="xs">
            <Text size="xs">{error}</Text>
          </Alert>
        ) : null}

        {/* TAB 1: SHIFT OPEN / CLOSE WITH CASH BALANCES */}
        {tab === 'shift' ? (
          <Stack gap="xs">
            {justClosedShift ? (
              <Alert color="brand" variant="light" title="Зміну закрито">
                <Stack gap={6}>
                  <Text size="xs">
                    Було на початку: <strong>{formatPosMoney(justClosedShift.openingCash)} ₴</strong> ·
                    Мало бути: <strong>{formatPosMoney(justClosedShift.expectedClosingCash ?? 0)} ₴</strong> ·
                    Перераховано: <strong>{formatPosMoney(justClosedShift.closingCash ?? 0)} ₴</strong> ·
                    Різниця: <strong>{(justClosedShift.cashDifference ?? 0) >= 0 ? '+' : ''}{formatPosMoney(justClosedShift.cashDifference ?? 0)} ₴</strong>
                  </Text>
                  {justClosedShift.closingReport ? (
                    <Group gap={6}>
                      <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={13} />} onClick={() => printXReportReceipt(justClosedShift.closingReport!, '58mm', justClosedShift)}>
                        Друк підсумку 58 мм
                      </Button>
                      <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={13} />} onClick={() => printXReportReceipt(justClosedShift.closingReport!, '80mm', justClosedShift)}>
                        80 мм
                      </Button>
                    </Group>
                  ) : null}
                </Stack>
              </Alert>
            ) : null}

            {!currentShift ? (
              <div className="pos-shift-panel">
                <Group justify="space-between" align="center" mb={8}>
                  <Group gap={6}>
                    <IconLockOpen size={15} className="pos-row-icon" />
                    <Text fw={700} size="xs">Відкриття касової зміни</Text>
                  </Group>
                  {state?.cashAccountCurrentBalance != null ? (
                    <Text size="xs" c="dimmed">
                      За програмою в касі зараз: <strong>{formatPosMoney(state.cashAccountCurrentBalance)} ₴</strong>
                    </Text>
                  ) : null}
                </Group>

                <Stack gap="xs">
                  <div className="pos-modal-amount-row">
                    <NumberInput
                      size="xs"
                      hideControls
                      label="Готівка на початок зміни"
                      min={0}
                      allowNegative={false}
                      decimalScale={2}
                      suffix=" ₴"
                      value={openingCash}
                      onChange={setOpeningCash}
                    />
                    <TextInput
                      size="xs"
                      label="Коментар (необов’язково)"
                      placeholder="Напр.: ранкова зміна"
                      maxLength={500}
                      value={openingNote}
                      onChange={(e) => setOpeningNote(e.currentTarget.value)}
                    />
                  </div>
                  {register?.enabled ? (
                    <>
                      <Switch
                        size="xs"
                        checked={openCbShift}
                        onChange={(e) => setOpenCbShift(e.currentTarget.checked)}
                        label={`Також відкрити фіскальну зміну (${register.label})`}
                      />
                      {openCbShift && openingCashNum > 0 ? (
                        <Switch
                          size="xs"
                          checked={serviceDepositCb}
                          onChange={(e) => setServiceDepositCb(e.currentTarget.checked)}
                          label={`Передати цю суму (${formatPosMoney(openingCashNum)} ₴) у фіскальну касу`}
                        />
                      ) : null}
                    </>
                  ) : null}
                  <Group justify="flex-end" gap="xs" mt={4}>
                    <Button size="xs" variant="default" disabled={shiftBusy} onClick={onClose}>
                      Скасувати
                    </Button>
                    <Button
                      size="xs"
                      leftSection={<IconLockOpen size={14} />}
                      loading={shiftBusy}
                      disabled={!canManageShift || loading}
                      onClick={() => void handleOpenShift()}
                    >
                      Відкрити зміну ({formatPosMoney(openingCashNum)} ₴)
                    </Button>
                  </Group>
                </Stack>
              </div>
            ) : (
              <div className="pos-shift-panel">
                <Group justify="space-between" align="center" mb={8}>
                  <div>
                    <Text fw={700} size="xs">Поточна відкрита зміна</Text>
                    <Text size="xs" c="dimmed">
                      Відкрито: {formatPosDateTime(null, currentShift.openedAt)} · {currentShift.openedBy} · {currentShift.organization}
                    </Text>
                  </div>
                  <Button size="compact-xs" variant="default" leftSection={<IconRefresh size={13} />} loading={loading} onClick={() => void loadState()}>
                    Оновити
                  </Button>
                </Group>

                {report ? (
                  <div className="pos-x-kpi-grid pos-x-kpi-grid-compact">
                    <div className="pos-x-kpi">
                      <span>Було на початку</span>
                      <strong>{formatPosMoney(report.openingCash)} ₴</strong>
                    </div>
                    <div className="pos-x-kpi">
                      <span>Оплатили готівкою</span>
                      <strong>{formatPosMoney(report.netCashReceipts)} ₴</strong>
                    </div>
                    <div className="pos-x-kpi">
                      <span>Оплатили карткою</span>
                      <strong>{formatPosMoney(report.netCardReceipts)} ₴</strong>
                    </div>
                    <div className="pos-x-kpi is-highlight">
                      <span>Має бути в касі</span>
                      <strong>{formatPosMoney(report.expectedCashInDrawer)} ₴</strong>
                    </div>
                  </div>
                ) : null}

                <Stack gap="xs" mt="xs">
                  <Group align="flex-end" gap="xs" wrap="wrap">
                    <NumberInput
                      size="xs"
                      hideControls
                      style={{ flex: '1 1 180px' }}
                      label="Скільки готівки насправді в касі"
                      min={0}
                      allowNegative={false}
                      decimalScale={2}
                      suffix=" ₴"
                      value={closingCash}
                      onChange={setClosingCash}
                    />
                    {report ? (
                      <Button size="xs" variant="default" onClick={() => setClosingCash(report.expectedCashInDrawer)}>
                        Сходиться ({formatPosMoney(report.expectedCashInDrawer)} ₴)
                      </Button>
                    ) : null}
                  </Group>

                  {report ? (
                    <Text size="xs" fw={600} c={liveDiff === 0 ? 'brand.8' : liveDiff > 0 ? 'blue.7' : 'red.7'}>
                      {liveDiff === 0
                        ? 'Каса сходиться точно (різниця 0,00 ₴).'
                        : liveDiff > 0
                          ? `Надлишок у касі: +${formatPosMoney(liveDiff)} ₴`
                          : `Нестача в касі: ${formatPosMoney(liveDiff)} ₴`}
                    </Text>
                  ) : null}

                  <TextInput
                    size="xs"
                    label="Коментар закриття (необов’язково)"
                    placeholder="Напр.: готівку перераховано, залишено на завтра…"
                    maxLength={500}
                    value={closingNote}
                    onChange={(e) => setClosingNote(e.currentTarget.value)}
                  />

                  {register?.enabled ? (
                    <Switch
                      size="xs"
                      checked={closeCbShift}
                      onChange={(e) => setCloseCbShift(e.currentTarget.checked)}
                      label={`Також закрити фіскальну зміну (${register.label})`}
                    />
                  ) : null}

                  <Group justify="flex-end" gap="xs" mt={4}>
                    <Button size="xs" variant="default" disabled={shiftBusy} onClick={onClose}>
                      Скасувати
                    </Button>
                    <Button
                      size="xs"
                      color="orange"
                      leftSection={<IconLock size={14} />}
                      loading={shiftBusy}
                      disabled={!canManageShift}
                      onClick={() => void handleCloseShift()}
                    >
                      Закрити зміну ({formatPosMoney(closingCashNum)} ₴)
                    </Button>
                  </Group>
                </Stack>
              </div>
            )}

            {/* Recent Closed Shifts */}
            {state && state.recentClosedShifts.length > 0 ? (
              <div>
                <Text size="xs" fw={700} c="dimmed" mb={6}>Останні закриті зміни</Text>
                <Stack gap={6}>
                  {state.recentClosedShifts.slice(0, 6).map((sh) => (
                    <div key={sh.id} className="pos-debt-history-row">
                      <div>
                        <Text size="xs" fw={600}>
                          {formatPosDateTime(null, sh.openedAt)} → {formatPosDateTime(null, sh.closedAt)}
                        </Text>
                        <Text size="xs" c="dimmed">
                          Початок: {formatPosMoney(sh.openingCash)} ₴ · Мало бути: {formatPosMoney(sh.expectedClosingCash ?? 0)} ₴ ·
                          У касі: {formatPosMoney(sh.closingCash ?? 0)} ₴
                          {sh.cashDifference ? ` · Різниця ${(sh.cashDifference > 0 ? '+' : '')}${formatPosMoney(sh.cashDifference)} ₴` : ''}
                        </Text>
                      </div>
                      {sh.closingReport ? (
                        <Group gap={4} wrap="nowrap">
                          <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={12} />} onClick={() => printXReportReceipt(sh.closingReport!, '58mm', sh)}>
                            58 мм
                          </Button>
                          <Button size="compact-xs" variant="default" onClick={() => printXReportReceipt(sh.closingReport!, '80mm', sh)}>
                            80 мм
                          </Button>
                        </Group>
                      ) : null}
                    </div>
                  ))}
                </Stack>
              </div>
            ) : null}
          </Stack>
        ) : null}

        {/* TAB 2: X-REPORT */}
        {tab === 'xreport' ? (
          <Stack gap="xs">
            <Group justify="space-between" align="flex-end" wrap="wrap" gap="xs">
              <Group gap="xs" align="flex-end">
                <TextInput
                  size="xs"
                  type="date"
                  label="Звіт за інший день (не обрано — поточна зміна)"
                  value={xDay}
                  onChange={(e) => {
                    const next = e.currentTarget.value
                    setXDay(next)
                    void handleLoadXReport(false, next)
                  }}
                />
                {xDay ? (
                  <Button size="xs" variant="subtle" onClick={() => { setXDay(''); void handleLoadXReport(false, '') }}>
                    Поточна зміна
                  </Button>
                ) : null}
              </Group>
              <Group gap={6} wrap="wrap">
                <Button size="xs" variant="default" leftSection={<IconRefresh size={14} />} loading={xLoading} onClick={() => void handleLoadXReport(false)}>
                  Оновити
                </Button>
                {register?.enabled ? (
                  <Button size="xs" variant="default" loading={xLoading} onClick={() => void handleLoadXReport(true)}>
                    Звіт із фіскальної каси
                  </Button>
                ) : null}
                {report ? (
                  <>
                    <Button size="xs" variant="default" leftSection={<IconPrinter size={14} />} onClick={() => printXReportReceipt(report, '58mm')}>
                      58 мм
                    </Button>
                    <Button size="xs" variant="default" leftSection={<IconPrinter size={14} />} onClick={() => printXReportReceipt(report, '80mm')}>
                      80 мм
                    </Button>
                  </>
                ) : null}
              </Group>
            </Group>

            {report ? (
              <div className="pos-x-report-sheet">
                <div className="pos-x-report-head">
                  <div>
                    <Text fw={700} size="sm">{report.organization}</Text>
                    <Text size="xs" c="dimmed">{report.scopeLabel}{report.store ? ` · ${report.store}` : ''}</Text>
                  </div>
                  <Text size="xs" c="dimmed">Сформовано: {formatPosDateTime(null, report.generatedAt)}</Text>
                </div>

                <div className="pos-x-kpi-grid">
                  <div className="pos-x-kpi">
                    <span>Готівкою за зміну</span>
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
                    <span>Має бути в касі</span>
                    <strong>{formatPosMoney(report.expectedCashInDrawer)} ₴</strong>
                  </div>
                </div>

                <div className="pos-x-table">
                  <div className="pos-x-row is-head"><span>Операція</span><span>Готівка</span><span>Картка</span><span>Разом</span></div>
                  <div className="pos-x-row">
                    <span>Готівка на початку зміни</span>
                    <strong>{formatPosMoney(report.openingCash)} ₴</strong>
                    <span>—</span>
                    <strong>{formatPosMoney(report.openingCash)} ₴</strong>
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
                  <div className="pos-x-row is-total">
                    <span>ПІДСУМОК ПО КАСІ</span>
                    <strong>{formatPosMoney(report.expectedCashInDrawer)} ₴</strong>
                    <strong>{formatPosMoney(report.netCardReceipts)} ₴</strong>
                    <strong>{formatPosMoney(report.expectedCashInDrawer + report.netCardReceipts)} ₴</strong>
                  </div>
                </div>

                {report.checkboxReportText ? (
                  <div className="pos-cb-xreport">
                    <Text size="xs" fw={700} mb={4}>
                      Звіт із фіскальної каси{report.checkboxReportSerial ? ` № ${report.checkboxReportSerial}` : ''}
                    </Text>
                    <pre>{report.checkboxReportText}</pre>
                  </div>
                ) : null}
              </div>
            ) : null}
          </Stack>
        ) : null}

        {/* TAB 3: CASH DEPOSIT / WITHDRAWAL */}
        {tab === 'cash' ? (
          <Stack gap="xs">
            {lastCashOp ? (
              <Alert color="brand" variant="light" p="xs" title={lastCashOp.kind === 'cash_in' ? 'Готівку додано в касу' : 'Готівку забрано з каси'}>
                <Group justify="space-between" wrap="wrap" gap="xs">
                  <Text size="xs">
                    <strong>{lastCashOp.kind === 'cash_in' ? '+' : '−'}{formatPosMoney(lastCashOp.amount)} ₴</strong> · {lastCashOp.reason}
                    {lastCashOp.fiscalCode ? ` · Електронний чек № ${lastCashOp.fiscalCode}` : ''}
                  </Text>
                  <Group gap={6}>
                    <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={13} />} onClick={() => printCashOperationSlip(lastCashOp, '58mm')}>
                      58 мм
                    </Button>
                    <Button size="compact-xs" variant="default" onClick={() => printCashOperationSlip(lastCashOp, '80mm')}>
                      80 мм
                    </Button>
                  </Group>
                </Group>
              </Alert>
            ) : null}

            <div className="pos-shift-panel">
              <Stack gap="xs">
                <SegmentedControl
                  fullWidth
                  size="xs"
                  value={cashOpKind}
                  onChange={(v) => {
                    setCashOpKind(v as 'cash_in' | 'cash_out')
                    setCashOpReason('')
                    setCashOpError('')
                  }}
                  data={[
                    {
                      value: 'cash_in',
                      label: (
                        <Group gap={5} justify="center">
                          <IconArrowDownLeft size={14} />
                          <span>Покласти в касу</span>
                        </Group>
                      ),
                    },
                    {
                      value: 'cash_out',
                      label: (
                        <Group gap={5} justify="center">
                          <IconArrowUpRight size={14} />
                          <span>Забрати з каси</span>
                        </Group>
                      ),
                    },
                  ]}
                />

                <div className="pos-modal-amount-row">
                  <NumberInput
                    size="xs"
                    hideControls
                    label="Сума, грн"
                    placeholder="0.00"
                    min={0.01}
                    allowNegative={false}
                    decimalScale={2}
                    suffix=" ₴"
                    leftSection={<IconCash size={14} />}
                    value={cashOpAmount}
                    onChange={setCashOpAmount}
                  />
                  <TextInput
                    size="xs"
                    required
                    label="Причина / коментар"
                    placeholder={cashOpKind === 'cash_in' ? 'Напр.: готівка на решту' : 'Напр.: здача виручки в сейф'}
                    maxLength={300}
                    value={cashOpReason}
                    onChange={(e) => setCashOpReason(e.currentTarget.value)}
                  />
                </div>

                <Group gap={5} wrap="wrap">
                  {(cashOpKind === 'cash_in' ? CASH_IN_PRESETS : CASH_OUT_PRESETS).map((preset) => (
                    <Button key={preset} size="compact-xs" variant="default" onClick={() => setCashOpReason(preset)}>
                      {preset}
                    </Button>
                  ))}
                </Group>

                {counterpartyAccountOptions.length > 0 ? (
                  <Select
                    size="xs"
                    clearable
                    label={cashOpKind === 'cash_in' ? 'Звідки взяли гроші (сейф / інша каса — необов’язково)' : 'Куди передали гроші (сейф / банк — необов’язково)'}
                    placeholder="Без переказу (просто додати або забрати)"
                    data={counterpartyAccountOptions}
                    value={cashOpCounterparty}
                    onChange={setCashOpCounterparty}
                  />
                ) : null}

                <Switch
                  size="xs"
                  checked={cashOpFiscal && Boolean(register?.enabled)}
                  disabled={!register?.enabled}
                  onChange={(e) => setCashOpFiscal(e.currentTarget.checked)}
                  label={
                    register?.enabled
                      ? `Записати у фіскальну касу (${register.label})`
                      : 'Онлайн-каса вимкнена'
                  }
                />

                {cashOpError ? (
                  <Alert color="red" variant="light" p="xs">
                    <Text size="xs">{cashOpError}</Text>
                  </Alert>
                ) : null}

                <Group justify="flex-end" gap="xs" mt={4}>
                  <Button size="xs" variant="default" disabled={cashOpBusy} onClick={onClose}>
                    Скасувати
                  </Button>
                  <Button
                    size="xs"
                    color={cashOpKind === 'cash_in' ? 'dark' : 'orange'}
                    loading={cashOpBusy}
                    disabled={!canManageShift}
                    onClick={() => void handleSubmitCashOp()}
                  >
                    {cashOpKind === 'cash_in' ? 'Покласти в касу' : 'Забрати з каси'}
                  </Button>
                </Group>
              </Stack>
            </div>

            {report && report.cashOperations.length > 0 ? (
              <div>
                <Text size="xs" fw={700} c="dimmed" mb={6}>Операції з готівкою за зміну ({report.cashOperations.length})</Text>
                <Stack gap={6}>
                  {report.cashOperations.map((op) => (
                    <div key={op.id} className="pos-debt-history-row">
                      <div>
                        <Group gap={6}>
                          <TableChip
                            tone={op.kind === 'cash_in' ? 'success' : 'warning'}
                            value={op.kind === 'cash_in' ? 'У касу' : 'З каси'}
                          />
                          <Text size="xs" fw={600}>{op.reason}</Text>
                          {op.sourceAccount && op.sourceAccount !== 'polivalko-native' ? (
                            <TableChip tone="source" value="DNTrade" />
                          ) : null}
                          {op.fiscalCode ? <TableChip tone="success" value={`Чек ${op.fiscalCode}`} /> : null}
                        </Group>
                        <Text size="xs" c="dimmed">
                          {formatPosDateTime(op.day, op.createdAt)} · {op.createdBy}
                          {op.counterpartyAccountTitle ? ` · ${op.kind === 'cash_in' ? 'з' : 'на'} ${op.counterpartyAccountTitle}` : ''}
                        </Text>
                      </div>
                      <Group gap={4} wrap="nowrap">
                        <Text size="xs" fw={700} ff="monospace" c={op.kind === 'cash_in' ? 'brand.8' : 'orange.8'}>
                          {op.kind === 'cash_in' ? '+' : '−'}{formatPosMoney(op.amount)} ₴
                        </Text>
                        <Button size="compact-xs" variant="default" onClick={() => printCashOperationSlip(op, '58mm')}>
                          58 мм
                        </Button>
                        {!op.fiscalCode && op.fiscalError ? (
                          <Button
                            size="compact-xs"
                            color="orange"
                            variant="light"
                            loading={retryingOpId === op.id}
                            onClick={() => void handleRetryCashOpFiscal(op.id)}
                          >
                            Повторити чек
                          </Button>
                        ) : null}
                      </Group>
                    </div>
                  ))}
                </Stack>
              </div>
            ) : null}
          </Stack>
        ) : null}
      </Stack>
    </Modal>
  )
}
