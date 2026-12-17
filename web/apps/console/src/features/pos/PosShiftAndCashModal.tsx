import { usePermissions } from '@/features/auth'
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
  IconBuilding,
  IconCash,
  IconExternalLink,
  IconLock,
  IconLockOpen,
  IconPrinter,
  IconRefresh,
  IconReportMoney,
} from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  closePosStoreShift,
  createPosCashOperation,
  getPosStoreShift,
  getPosXReport,
  listPosOrganizations,
  openPosStoreShift,
  retryPosCashOpFiscalize,
  type PosCashOperation,
  type PosOrgOption,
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
  safeHttpUrl,
} from './posPrint'
import { toPosMoney } from './posNumberInput'

export type ShiftModalTab = 'shift' | 'xreport' | 'cash'

type PosShiftAndCashModalProps = {
  opened: boolean
  initialTab: ShiftModalTab
  orgId: string | null
  defaultOrgId?: string | null
  storeId: string | null
  register: PosRegisterContext | null
  allRegisters?: PosRegisterContext[]
  canManageShift: boolean
  onClose: () => void
  onChanged: () => void
}

const ALL_ORGS_VALUE = '__all__'
const CASH_IN_PRESETS = ['Готівка на решту', 'Поповнення з сейфа', 'Додали готівку в касу']
const CASH_OUT_PRESETS = ['Забрали готівку в сейф', 'Передали власнику', 'Внесення готівки до банку', 'Дрібні витрати магазину']

function roundMoney(value: number): number {
  return Math.round((value + Number.EPSILON) * 100) / 100
}

function mergeXReports(reports: PosXReport[], dayVal: string): PosXReport | null {
  if (reports.length === 0) return null
  const first = reports[0]
  const sum = (pick: (r: PosXReport) => number) => roundMoney(reports.reduce((acc, r) => acc + pick(r), 0))
  const sumInt = (pick: (r: PosXReport) => number) => reports.reduce((acc, r) => acc + pick(r), 0)

  const seenOps = new Set<string>()
  const cashOperations: PosCashOperation[] = []
  for (const r of reports) {
    for (const op of r.cashOperations) {
      if (!seenOps.has(op.id)) {
        seenOps.add(op.id)
        cashOperations.push(op)
      }
    }
  }
  cashOperations.sort((a, b) => (b.createdAt ?? '').localeCompare(a.createdAt ?? '') || b.id.localeCompare(a.id))

  return {
    shiftId: null,
    scopeLabel: dayVal ? first.scopeLabel : 'Поточна зміна / сьогодні (усі ФОПи)',
    generatedAt: first.generatedAt,
    periodFrom: null,
    periodTo: first.periodTo,
    orgId: first.orgId,
    organization: `Усі ФОПи (${reports.length})`,
    organizationTaxId: null,
    storeId: first.storeId,
    store: first.store,
    registerId: null,
    registerLabel: null,
    openingCash: sum((r) => r.openingCash),
    salesCount: sumInt((r) => r.salesCount),
    salesGross: sum((r) => r.salesGross),
    discountsTotal: sum((r) => r.discountsTotal),
    salesTotal: sum((r) => r.salesTotal),
    salesCash: sum((r) => r.salesCash),
    salesCard: sum((r) => r.salesCard),
    salesDebt: sum((r) => r.salesDebt),
    salesCertificate: sum((r) => r.salesCertificate),
    returnsCount: sumInt((r) => r.returnsCount),
    returnsTotal: sum((r) => r.returnsTotal),
    returnsCash: sum((r) => r.returnsCash),
    returnsCard: sum((r) => r.returnsCard),
    debtRepaymentsCount: sumInt((r) => r.debtRepaymentsCount),
    debtRepaymentsTotal: sum((r) => r.debtRepaymentsTotal),
    debtRepaymentsCash: sum((r) => r.debtRepaymentsCash),
    debtRepaymentsCard: sum((r) => r.debtRepaymentsCard),
    certificateSalesCount: sumInt((r) => r.certificateSalesCount),
    certificateSalesTotal: sum((r) => r.certificateSalesTotal),
    certificateSalesCash: sum((r) => r.certificateSalesCash),
    certificateSalesCard: sum((r) => r.certificateSalesCard),
    cashInCount: sumInt((r) => r.cashInCount),
    cashInTotal: sum((r) => r.cashInTotal),
    cashOutCount: sumInt((r) => r.cashOutCount),
    cashOutTotal: sum((r) => r.cashOutTotal),
    netCashReceipts: sum((r) => r.netCashReceipts),
    netCardReceipts: sum((r) => r.netCardReceipts),
    expectedCashInDrawer: sum((r) => r.expectedCashInDrawer),
    cashOperations,
    checkboxReportText: null,
    checkboxReportSerial: null,
    checkboxReportError: null,
  }
}

export function PosShiftAndCashModal({
  opened,
  initialTab,
  orgId,
  defaultOrgId = null,
  storeId,
  register,
  allRegisters = [],
  canManageShift,
  onClose,
  onChanged,
}: PosShiftAndCashModalProps) {
  const { isSuperuser } = usePermissions()
  const preferredSingleOrgId = useMemo(() => {
    if (register && !register.isEcommerce && register.orgId) return register.orgId
    const retailActive = allRegisters.find((r) => !r.isEcommerce && r.activeInPos && r.enabled && r.orgId)
    if (retailActive?.orgId) return retailActive.orgId
    if (defaultOrgId) return defaultOrgId
    return orgId
  }, [register, allRegisters, defaultOrgId, orgId])

  const [tab, setTab] = useState<ShiftModalTab>(initialTab)
  const [selectedOrgId, setSelectedOrgId] = useState<string | null>(preferredSingleOrgId)
  const [xAllOrgs, setXAllOrgs] = useState(initialTab === 'xreport')
  const [extraOrgs, setExtraOrgs] = useState<PosOrgOption[]>([])
  const [orgsLoaded, setOrgsLoaded] = useState(false)
  const [state, setState] = useState<PosStoreShiftState | null>(null)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const loadSeqRef = useRef(0)
  const xReportSeqRef = useRef(0)
  const stateAbortRef = useRef<AbortController | null>(null)
  const xAbortRef = useRef<AbortController | null>(null)
  const xModeRef = useRef({ xAllOrgs: initialTab === 'xreport', xDay: '' })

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
  const [xAllOrgsWarning, setXAllOrgsWarning] = useState('')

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

  const activeOrgId = selectedOrgId ?? preferredSingleOrgId

  const findRegisterForOrg = useCallback(
    (targetOrgId: string | null): PosRegisterContext | null => {
      if (!targetOrgId) {
        return register && register.enabled && (!register.isEcommerce || register.activeInPos) ? register : null
      }
      if (register && register.orgId === targetOrgId && register.enabled && (!register.isEcommerce || register.activeInPos)) {
        return register
      }
      return (
        allRegisters.find((r) => r.orgId === targetOrgId && !r.isEcommerce && r.activeInPos && r.enabled) ??
        allRegisters.find((r) => r.orgId === targetOrgId && r.activeInPos && r.enabled) ??
        allRegisters.find((r) => r.orgId === targetOrgId && !r.isEcommerce && r.enabled) ??
        null
      )
    },
    [register, allRegisters],
  )

  const activeRegister = useMemo(() => findRegisterForOrg(activeOrgId), [findRegisterForOrg, activeOrgId])

  const liveReportOrgId = state?.liveReport?.orgId ?? null
  const liveReportOrgTitle = state?.liveReport?.organization ?? null

  const orgOptions = useMemo(() => {
    const map = new Map<string, string>()
    for (const o of extraOrgs) {
      map.set(o.orgId, o.title)
    }
    for (const r of allRegisters) {
      if (r.orgId && !map.has(r.orgId)) {
        map.set(r.orgId, r.organization?.trim() || r.label)
      }
    }
    if (register?.orgId && !map.has(register.orgId)) {
      map.set(register.orgId, register.organization?.trim() || register.label)
    }
    if (liveReportOrgId && liveReportOrgTitle && !map.has(liveReportOrgId)) {
      map.set(liveReportOrgId, liveReportOrgTitle)
    }
    return [...map.entries()]
      .map(([value, label]) => ({ value, label }))
      .sort((a, b) => a.label.localeCompare(b.label, 'uk'))
  }, [extraOrgs, allRegisters, register, liveReportOrgId, liveReportOrgTitle])

  const orgOptionsRef = useRef(orgOptions)
  useEffect(() => {
    orgOptionsRef.current = orgOptions
  }, [orgOptions])

  const orgIdsKey = useMemo(() => orgOptions.map((o) => o.value).join(','), [orgOptions])

  const selectOrgOptions = useMemo(() => {
    if (tab === 'xreport' && orgOptions.length > 1) {
      return [{ value: ALL_ORGS_VALUE, label: `Усі ФОПи (${orgOptions.length})` }, ...orgOptions]
    }
    return orgOptions
  }, [tab, orgOptions])

  const loadAllOrgsXReport = useCallback(
    async (dayVal: string) => {
      const currentOrgs = orgOptionsRef.current
      if (currentOrgs.length === 0) return
      xAbortRef.current?.abort()
      const controller = new AbortController()
      xAbortRef.current = controller
      const seq = ++xReportSeqRef.current
      setXLoading(true)
      setXAllOrgsWarning('')
      try {
        const settled = await Promise.allSettled(
          currentOrgs.map((opt) =>
            getPosXReport(
              {
                orgId: opt.value,
                storeId,
                registerId: findRegisterForOrg(opt.value)?.id ?? null,
                day: dayVal || null,
                includeCheckbox: false,
              },
              controller.signal,
            ),
          ),
        )
        if (controller.signal.aborted || seq !== xReportSeqRef.current) return
        const valid: PosXReport[] = []
        const failedLabels: string[] = []
        settled.forEach((entry, idx) => {
          const label = currentOrgs[idx]?.label ?? 'ФОП'
          if (entry.status === 'fulfilled' && entry.value.data != null) {
            valid.push(entry.value.data)
          } else {
            failedLabels.push(label)
          }
        })
        const merged = mergeXReports(valid, dayVal)
        if (merged) {
          setXReport(merged)
          if (failedLabels.length > 0) {
            setXAllOrgsWarning(`Частковий звіт: не вдалося завантажити дані для ${failedLabels.join(', ')}.`)
          }
        } else {
          setXReport(null)
          notifyError('Не вдалося завантажити зведений звіт за ФОПами.')
        }
      } finally {
        if (xAbortRef.current === controller) xAbortRef.current = null
        if (seq === xReportSeqRef.current) setXLoading(false)
      }
    },
    [storeId, findRegisterForOrg],
  )

  useEffect(() => {
    xModeRef.current = { xAllOrgs, xDay }
  }, [xAllOrgs, xDay])

  useEffect(() => {
    return () => {
      stateAbortRef.current?.abort()
      xAbortRef.current?.abort()
    }
  }, [])

  const activeRegisterId = activeRegister?.id ?? null

  const loadState = useCallback(async () => {
    if (!activeOrgId || !storeId) return
    stateAbortRef.current?.abort()
    const controller = new AbortController()
    stateAbortRef.current = controller
    const seq = ++loadSeqRef.current
    setLoading(true)
    setError('')
    try {
      const res = await getPosStoreShift(activeOrgId, storeId, activeRegisterId, controller.signal)
      if (controller.signal.aborted || seq !== loadSeqRef.current) return
      if (!res.data) {
        setError(problemMessage(res.error, 'Не вдалося завантажити дані про зміну.'))
        return
      }
      setState(res.data)
      if (!xModeRef.current.xAllOrgs && !xModeRef.current.xDay) {
        setXReport(res.data.liveReport)
      }
      if (!res.data.currentShift) {
        setOpeningCash(res.data.suggestedOpeningCash ?? '')
      } else {
        setClosingCash(res.data.liveReport?.expectedCashInDrawer ?? '')
      }
    } catch {
      if (!controller.signal.aborted && seq === loadSeqRef.current) {
        setError('Не вдалося завантажити дані про зміну.')
      }
    } finally {
      if (stateAbortRef.current === controller) stateAbortRef.current = null
      if (seq === loadSeqRef.current) setLoading(false)
    }
  }, [activeOrgId, storeId, activeRegisterId])

  const [prevModalKey, setPrevModalKey] = useState(() => (opened ? `open:${initialTab}` : 'closed'))
  const modalKey = opened ? `open:${initialTab}` : 'closed'
  if (modalKey !== prevModalKey) {
    setPrevModalKey(modalKey)
    if (opened) {
      const defaultAll = initialTab === 'xreport'
      setTab(initialTab)
      setSelectedOrgId(preferredSingleOrgId)
      setXAllOrgs(defaultAll)
      setXAllOrgsWarning('')
      setOrgsLoaded(false)
      setState(null)
      setJustClosedShift(null)
      setLastCashOp(null)
      setCashOpError('')
      setCashOpCounterparty(null)
      setXDay('')
      if (defaultAll) setXReport(null)
    }
  }

  useEffect(() => {
    if (!opened) return
    const controller = new AbortController()
    void listPosOrganizations(controller.signal)
      .then((rows) => {
        if (controller.signal.aborted) return
        if (rows.length > 0) setExtraOrgs(rows)
        setOrgsLoaded(true)
      })
      .catch(() => {
        if (!controller.signal.aborted) setOrgsLoaded(true)
      })
    return () => controller.abort()
  }, [opened])

  useEffect(() => {
    if (!opened) return
    const timer = window.setTimeout(() => void loadState(), 0)
    return () => {
      window.clearTimeout(timer)
      stateAbortRef.current?.abort()
    }
  }, [opened, loadState])

  useEffect(() => {
    if (!opened || !orgsLoaded || !xAllOrgs) return
    if (orgOptionsRef.current.length <= 1) {
      const timer = window.setTimeout(() => setXAllOrgs(false), 0)
      return () => window.clearTimeout(timer)
    }
    const timer = window.setTimeout(() => void loadAllOrgsXReport(xDay), 0)
    return () => {
      window.clearTimeout(timer)
      xAbortRef.current?.abort()
    }
  }, [opened, orgsLoaded, xAllOrgs, orgIdsKey, xDay, loadAllOrgsXReport])

  const openingCashNum = toPosMoney(openingCash)
  const closingCashNum = toPosMoney(closingCash)

  const handleOpenShift = async () => {
    if (!activeOrgId || !storeId || shiftBusy || !canManageShift) return
    setShiftBusy(true)
    setError('')
    try {
      const res = await withCsrf((headers) =>
        openPosStoreShift(headers, {
          id: crypto.randomUUID(),
          orgId: activeOrgId,
          storeId,
          registerId: activeRegister?.id ?? null,
          openingCash: openingCashNum,
          openingNote: openingNote.trim() || null,
          openCheckboxShift: openCbShift && Boolean(activeRegister?.enabled),
          serviceDepositInCheckbox: serviceDepositCb && openCbShift && Boolean(activeRegister?.enabled),
        }),
      )
      if (!res.data) {
        const msg = problemMessage(res.error, 'Не вдалося відкрити зміну.')
        setError(msg)
        notifyError(msg)
        return
      }
      setState(res.data)
      if (!xModeRef.current.xAllOrgs && !xModeRef.current.xDay) {
        setXReport(res.data.liveReport)
      }
      setClosingCash(res.data.liveReport?.expectedCashInDrawer ?? '')
      setOpeningNote('')
      setJustClosedShift(null)
      notifySuccess(`Зміну відкрито. Готівки в касі: ${formatPosMoney(openingCashNum)} ₴.`)
      onChanged()
    } finally {
      setShiftBusy(false)
    }
  }

  const scopedState = state && state.orgId === activeOrgId ? state : null

  const handleCloseShift = async () => {
    if (!scopedState?.currentShift || closingCash === '' || loading || shiftBusy || !canManageShift) return
    setShiftBusy(true)
    setError('')
    try {
      const res = await withCsrf((headers) =>
        closePosStoreShift(headers, {
          shiftId: scopedState.currentShift!.id,
          closingCash: closingCashNum,
          closingNote: closingNote.trim() || null,
          closeCheckboxShift: closeCbShift && Boolean(activeRegister?.enabled),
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
      notifySuccess(res.data.closingCash == null ? 'Зміну закрито.' : `Зміну закрито. Готівки в касі: ${formatPosMoney(res.data.closingCash)} ₴.`)
      onChanged()
      await loadState()
    } finally {
      setShiftBusy(false)
    }
  }

  const handleLoadXReport = useCallback(
    async (includeCheckbox: boolean, overrideDay?: string, overrideOrgId?: string | null) => {
      const dayVal = overrideDay !== undefined ? overrideDay : xDay
      if (overrideOrgId === ALL_ORGS_VALUE || (overrideOrgId === undefined && xAllOrgs)) {
        await loadAllOrgsXReport(dayVal)
        return
      }
      const targetOrgId = overrideOrgId !== undefined ? overrideOrgId : activeOrgId
      if (!targetOrgId) return
      const targetReg = findRegisterForOrg(targetOrgId)
      xAbortRef.current?.abort()
      const controller = new AbortController()
      xAbortRef.current = controller
      const seq = ++xReportSeqRef.current
      setXLoading(true)
      setXAllOrgsWarning('')
      try {
        const res = await getPosXReport(
          {
            orgId: targetOrgId,
            storeId,
            registerId: targetReg?.id ?? null,
            day: dayVal || null,
            includeCheckbox,
          },
          controller.signal,
        )
        if (controller.signal.aborted || seq !== xReportSeqRef.current) return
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
      } catch {
        if (!controller.signal.aborted && seq === xReportSeqRef.current) {
          notifyError('Не вдалося завантажити звіт за зміну.')
        }
      } finally {
        if (xAbortRef.current === controller) xAbortRef.current = null
        if (seq === xReportSeqRef.current) setXLoading(false)
      }
    },
    [activeOrgId, storeId, xDay, xAllOrgs, findRegisterForOrg, loadAllOrgsXReport],
  )

  const handleOrgChange = (nextVal: string | null) => {
    if (!nextVal) return
    xAbortRef.current?.abort()
    xReportSeqRef.current++
    setXAllOrgsWarning('')
    setError('')
    setJustClosedShift(null)
    setLastCashOp(null)
    setCashOpError('')
    setCashOpCounterparty(null)
    if (nextVal === ALL_ORGS_VALUE) {
      xModeRef.current = { xAllOrgs: true, xDay }
      setXAllOrgs(true)
      setXReport(null)
      return
    }
    if (nextVal !== activeOrgId) {
      stateAbortRef.current?.abort()
      setState(null)
      setLoading(true)
    }
    xModeRef.current = { xAllOrgs: false, xDay }
    setXAllOrgs(false)
    setSelectedOrgId(nextVal)
    setXReport(null)
    if (xDay) {
      void handleLoadXReport(false, xDay, nextVal)
    }
  }

  const handleTabChange = (nextTab: ShiftModalTab) => {
    setTab(nextTab)
    if (nextTab !== 'xreport' && xAllOrgs) {
      xAbortRef.current?.abort()
      xReportSeqRef.current++
      xModeRef.current = { xAllOrgs: false, xDay: '' }
      setXAllOrgs(false)
      setXDay('')
      setXAllOrgsWarning('')
      setXReport(scopedState?.liveReport ?? null)
    }
  }

  const handleSubmitCashOp = async () => {
    if (!activeOrgId || !storeId || !scopedState || loading || cashOpBusy || !canManageShift) return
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
          orgId: activeOrgId,
          storeId,
          registerId: activeRegister?.id ?? null,
          kind: cashOpKind,
          amount: amt,
          reason: cashOpReason.trim(),
          cashAccountId: activeRegister?.cashAccountId ?? null,
          counterpartyAccountId: cashOpCounterparty || null,
          issueFiscalReceipt: cashOpFiscal && Boolean(activeRegister?.enabled),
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
    if (!canManageShift || retryingOpId) return
    setRetryingOpId(id)
    try {
      const res = await withCsrf((headers) => retryPosCashOpFiscalize(headers, id))
      if (res.data) {
        if (lastCashOp?.id === id) setLastCashOp(res.data)
        await loadState()
        if (res.data.fiscalCode) notifySuccess(`Фіскальний чек оформлено: № ${res.data.fiscalCode}`)
        else if (res.data.fiscalError) notifyError(`Не вдалося оформити чек: ${res.data.fiscalError}`)
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося передати чек у ДПС.'))
      }
    } finally {
      setRetryingOpId(null)
    }
  }

  const liveReport = isSuperuser ? scopedState?.liveReport ?? null : null
  const report = xAllOrgs || xDay ? xReport : (xReport ?? liveReport)
  const currentShift = scopedState?.currentShift ?? null
  const liveDiff = currentShift && liveReport
    ? Math.round((closingCashNum - liveReport.expectedCashInDrawer) * 100) / 100
    : 0

  const primaryCashAccountId =
    activeRegister?.cashAccountId ?? scopedState?.orgAccounts.find((a) => a.kind === 'cash')?.id ?? null
  const counterpartyAccountOptions = (scopedState?.orgAccounts ?? [])
    .filter((a) => a.id !== primaryCashAccountId)
    .map((a) => ({
      value: a.id,
      label: `${a.title} (${a.kind === 'bank' ? 'банк' : 'каса'})`,
    }))

  return (
    <Modal
      className="pos-modal"
      opened={opened}
      onClose={onClose}
      title={
        <Group gap="xs">
          <IconReportMoney size={18} />
          <Text fw={700} size="sm">Зміна та готівка в касі</Text>
          {!(tab === 'xreport' && xAllOrgs) ? (
            currentShift ? (
              <TableChip dot tone="success" value="Зміна відкрита" />
            ) : (
              <TableChip dot tone="neutral" value="Зміна закрита" />
            )
          ) : null}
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
          onChange={(v) => handleTabChange(v as ShiftModalTab)}
          data={[
            { value: 'shift', label: currentShift ? 'Зміна і закриття' : 'Відкрити зміну' },
            ...(isSuperuser ? [{ value: 'xreport', label: 'Підсумок за зміну' }] : []),
            { value: 'cash', label: 'Покласти / Забрати' },
          ]}
        />

        {selectOrgOptions.length > 0 ? (
          <Select
            size="xs"
            label="Організація (ФОП)"
            leftSection={<IconBuilding size={14} />}
            searchable
            filter={smartOptionsFilter}
            allowDeselect={false}
            disabled={selectOrgOptions.length <= 1 || shiftBusy || cashOpBusy}
            data={selectOrgOptions}
            value={tab === 'xreport' && xAllOrgs ? ALL_ORGS_VALUE : activeOrgId}
            onChange={handleOrgChange}
          />
        ) : null}

        {error ? (
          <Alert color="red" variant="light" p="xs">
            <Text size="xs">{error}</Text>
          </Alert>
        ) : null}

        {/* TAB 1: SHIFT OPEN / CLOSE WITH CASH BALANCES */}
        {tab === 'shift' ? (
          <Stack gap="xs">
            {isSuperuser && justClosedShift ? (
              <Alert color="brand" variant="light" title="Зміну закрито">
                <Stack gap={6}>
                  <Text size="xs">
                    Було на початку: <strong>{formatPosMoney(justClosedShift.openingCash ?? 0)} ₴</strong> ·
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
                  {isSuperuser && scopedState?.cashAccountCurrentBalance != null ? (
                    <Text size="xs" c="dimmed">
                      За програмою в касі зараз: <strong>{formatPosMoney(scopedState.cashAccountCurrentBalance)} ₴</strong>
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
                  {activeRegister?.enabled ? (
                    <>
                      <Switch
                        size="xs"
                        checked={openCbShift}
                        onChange={(e) => setOpenCbShift(e.currentTarget.checked)}
                        label={`Також відкрити фіскальну зміну (${activeRegister.label})`}
                      />
                      {openCbShift && openingCashNum > 0 ? (
                        <Switch
                          size="xs"
                          checked={serviceDepositCb}
                          onChange={(e) => setServiceDepositCb(e.currentTarget.checked)}
                          label={`Передати цю суму (${formatPosMoney(openingCashNum)} ₴) у ПРРО`}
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

                {liveReport ? (
                  <div className="pos-x-kpi-grid pos-x-kpi-grid-compact">
                    <div className="pos-x-kpi">
                      <span>Було на початку</span>
                      <strong>{formatPosMoney(liveReport.openingCash)} ₴</strong>
                    </div>
                    <div className="pos-x-kpi">
                      <span>Оплатили готівкою</span>
                      <strong>{formatPosMoney(liveReport.netCashReceipts)} ₴</strong>
                    </div>
                    <div className="pos-x-kpi">
                      <span>Оплатили карткою</span>
                      <strong>{formatPosMoney(liveReport.netCardReceipts)} ₴</strong>
                    </div>
                    <div className="pos-x-kpi is-highlight">
                      <span>Має бути в касі</span>
                      <strong>{formatPosMoney(liveReport.expectedCashInDrawer)} ₴</strong>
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
                    {liveReport ? (
                      <Button size="xs" variant="default" onClick={() => setClosingCash(liveReport.expectedCashInDrawer)}>
                        Сходиться ({formatPosMoney(liveReport.expectedCashInDrawer)} ₴)
                      </Button>
                    ) : null}
                  </Group>

                  {liveReport ? (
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

                  {activeRegister?.enabled ? (
                    <Switch
                      size="xs"
                      checked={closeCbShift}
                      onChange={(e) => setCloseCbShift(e.currentTarget.checked)}
                      label={`Також закрити фіскальну зміну (${activeRegister.label})`}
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
                      disabled={!canManageShift || loading || !scopedState || closingCash === ''}
                      onClick={() => void handleCloseShift()}
                    >
                      Закрити зміну{closingCash === '' ? '' : ` (${formatPosMoney(closingCashNum)} ₴)`}
                    </Button>
                  </Group>
                </Stack>
              </div>
            )}

            {/* Recent Closed Shifts */}
            {isSuperuser && scopedState && scopedState.recentClosedShifts.length > 0 ? (
              <div>
                <Text size="xs" fw={700} c="dimmed" mb={6}>Останні закриті зміни</Text>
                <Stack gap={6}>
                  {scopedState.recentClosedShifts.slice(0, 6).map((sh) => (
                    <div key={sh.id} className="pos-debt-history-row">
                      <div>
                        <Text size="xs" fw={600}>
                          {formatPosDateTime(null, sh.openedAt)} → {formatPosDateTime(null, sh.closedAt)}
                        </Text>
                        <Text size="xs" c="dimmed">
                          Початок: {formatPosMoney(sh.openingCash ?? 0)} ₴ · Мало бути: {formatPosMoney(sh.expectedClosingCash ?? 0)} ₴ ·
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
        {isSuperuser && tab === 'xreport' ? (
          <Stack gap="xs">
            <Group justify="space-between" align="flex-end" wrap="wrap" gap="xs">
              <Group gap="xs" align="flex-end">
                <AppDateInput
                  size="xs"
                  label="Звіт за інший день (не обрано — поточна зміна)"
                  value={xDay}
                  onChange={(next) => {
                    xModeRef.current = { xAllOrgs, xDay: next }
                    setXDay(next)
                    if (!xAllOrgs) {
                      setXReport(null)
                      void handleLoadXReport(false, next)
                    }
                  }}
                />
                {xDay ? (
                  <Button
                    size="xs"
                    variant="subtle"
                    onClick={() => {
                      xModeRef.current = { xAllOrgs, xDay: '' }
                      setXDay('')
                      if (!xAllOrgs) {
                        setXReport(null)
                        void handleLoadXReport(false, '')
                      }
                    }}
                  >
                    Поточна зміна
                  </Button>
                ) : null}
              </Group>
              <Group gap={6} wrap="wrap">
                <Button size="xs" variant="default" leftSection={<IconRefresh size={14} />} loading={xLoading} onClick={() => void handleLoadXReport(false)}>
                  Оновити
                </Button>
                {!xAllOrgs && activeRegister?.enabled ? (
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

            {xAllOrgs && xAllOrgsWarning ? (
              <Alert color="orange" variant="light" p="xs">
                <Text size="xs">{xAllOrgsWarning}</Text>
              </Alert>
            ) : null}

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
                    <span>ПІДСУМОК КАСИ</span>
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
                    {lastCashOp.fiscalCode ? ` · Фіскальний чек № ${lastCashOp.fiscalCode}` : ''}
                  </Text>
                  <Group gap={6}>
                    {(() => {
                      const lastFiscalUrl = safeHttpUrl(lastCashOp.fiscalUrl)
                      return lastFiscalUrl ? (
                        <Button
                          component="a"
                          href={lastFiscalUrl}
                          target="_blank"
                          rel="noreferrer"
                          size="compact-xs"
                          variant="light"
                          color="teal"
                          rightSection={<IconExternalLink size={12} />}
                        >
                          Чек ДПС
                        </Button>
                      ) : null
                    })()}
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
                    placeholder={cashOpKind === 'cash_in' ? 'Напр.: готівка на решту' : 'Напр.: передача готівки в сейф'}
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
                  checked={cashOpFiscal && Boolean(activeRegister?.enabled)}
                  disabled={!activeRegister?.enabled}
                  onChange={(e) => setCashOpFiscal(e.currentTarget.checked)}
                  label={
                    activeRegister?.enabled
                      ? `Записати в ПРРО (${activeRegister.label})`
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
                    disabled={!canManageShift || loading || !scopedState}
                    onClick={() => void handleSubmitCashOp()}
                  >
                    {cashOpKind === 'cash_in' ? 'Покласти в касу' : 'Забрати з каси'}
                  </Button>
                </Group>
              </Stack>
            </div>

            {liveReport && liveReport.cashOperations.length > 0 ? (
              <div>
                <Text size="xs" fw={700} c="dimmed" mb={6}>Операції з готівкою за зміну ({liveReport.cashOperations.length})</Text>
                <Stack gap={6}>
                  {liveReport.cashOperations.map((op) => (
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
                        {(() => {
                          const opFiscalUrl = safeHttpUrl(op.fiscalUrl)
                          return opFiscalUrl ? (
                            <Button
                              component="a"
                              href={opFiscalUrl}
                              target="_blank"
                              rel="noreferrer"
                              size="compact-xs"
                              variant="subtle"
                              color="teal"
                              rightSection={<IconExternalLink size={12} />}
                            >
                              Чек ДПС
                            </Button>
                          ) : null
                        })()}
                        <Button size="compact-xs" variant="default" onClick={() => printCashOperationSlip(op, '58mm')}>
                          58 мм
                        </Button>
                        {!op.fiscalCode && op.fiscalError && canManageShift ? (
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
