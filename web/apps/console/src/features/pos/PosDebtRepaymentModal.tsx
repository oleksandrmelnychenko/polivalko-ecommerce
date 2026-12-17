import { usePermissions } from '@/features/auth'
import {
  ActionIcon,
  Alert,
  Button,
  CloseButton,
  Group,
  Modal,
  NumberInput,
  SegmentedControl,
  Select,
  Stack,
  Switch,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import {
  IconCheck,
  IconExternalLink,
  IconPrinter,
  IconRefresh,
  IconSearch,
  IconWallet,
} from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  getPosPartnerDebtDetail,
  listPosDebtors,
  repayPosDebt,
  retryPosRepaymentFiscalize,
  type PosDebtRepayment,
  type PosDebtor,
  type PosPartnerDebtDetail,
  type PosRegisterContext,
} from './posApi'
import {
  formatPosDateTime,
  formatPosMoney,
  printDebtRepaymentReceipt,
  resolveFiscalReceiptLinks,
} from './posPrint'
import { toPosMoney } from './posNumberInput'

type PayMode = 'cash' | 'card' | 'mixed'

type PosDebtRepaymentModalProps = {
  opened: boolean
  initialPartnerId: string | null
  activeRegister: PosRegisterContext | null
  allRegisters: PosRegisterContext[]
  storeId: string | null
  canPay: boolean
  onClose: () => void
  onRepaid: () => void
}

function roundMoney(v: number): number {
  return Math.round((v + Number.EPSILON) * 100) / 100
}

export function PosDebtRepaymentModal({
  opened,
  initialPartnerId,
  activeRegister,
  allRegisters,
  storeId,
  canPay,
  onClose,
  onRepaid,
}: PosDebtRepaymentModalProps) {
  const { isSuperuser } = usePermissions()
  const [search, setSearch] = useState('')
  const [debtors, setDebtors] = useState<PosDebtor[]>([])
  const [loadingDebtors, setLoadingDebtors] = useState(false)
  const [selectedPartnerId, setSelectedPartnerId] = useState<string | null>(null)
  const [detail, setDetail] = useState<PosPartnerDebtDetail | null>(null)
  const [loadingDetail, setLoadingDetail] = useState(false)

  // Repayment form state
  const [repayId, setRepayId] = useState<string>(() => crypto.randomUUID())
  const [selectedOrgId, setSelectedOrgId] = useState<string | null>(null)
  const [selectedItemKey, setSelectedItemKey] = useState<string>('auto')
  const [amount, setAmount] = useState<number | string>(0)
  const [payMode, setPayMode] = useState<PayMode>('cash')
  const [mixedCash, setMixedCash] = useState<number>(0)
  const [mixedDraft, setMixedDraft] = useState<{ field: 'cash' | 'card'; value: number | string } | null>(null)
  const [issueFiscal, setIssueFiscal] = useState(true)
  const [note, setNote] = useState('')
  const [submitting, setSubmitting] = useState(false)
  const [submitError, setSubmitError] = useState('')
  const [lastRepayment, setLastRepayment] = useState<PosDebtRepayment | null>(null)
  const [retryingId, setRetryingId] = useState<string | null>(null)

  const needsSearch = !isSuperuser && (search.match(/[\p{L}\p{N}]/gu)?.length ?? 0) < 3
  const loadDebtors = useCallback(async (q: string) => {
    if (needsSearch) {
      setDebtors([])
      return
    }
    setLoadingDebtors(true)
    try {
      const res = await listPosDebtors(q)
      if (res.data) {
        setDebtors(res.data)
      }
    } finally {
      setLoadingDebtors(false)
    }
  }, [needsSearch])

  const loadDetail = useCallback(async (partnerId: string) => {
    setLoadingDetail(true)
    setSubmitError('')
    try {
      const res = await getPosPartnerDebtDetail(partnerId)
      if (res.data) {
        setDetail(res.data)
        const firstOrg =
          res.data.openItems.find((i) => i.orgId === activeRegister?.orgId)?.orgId ??
          res.data.openItems[0]?.orgId ??
          null
        setSelectedOrgId(firstOrg)
        setSelectedItemKey('auto')
        const orgDue = firstOrg
          ? roundMoney(
              res.data.openItems
                .filter((i) => i.orgId === firstOrg && i.itemKind !== 'dntrade')
                .reduce((s, i) => s + i.due, 0),
            )
          : 0
        setAmount(orgDue)
        setMixedCash(roundMoney(orgDue / 2))
        setRepayId(crypto.randomUUID())
        setNote('')
      }
    } finally {
      setLoadingDetail(false)
    }
  }, [activeRegister?.orgId])

  const [prevOpenKey, setPrevOpenKey] = useState<string>('')
  const openKey = opened ? `open:${initialPartnerId ?? ''}` : 'closed'
  if (openKey !== prevOpenKey) {
    setPrevOpenKey(openKey)
    if (opened) {
      setLastRepayment(null)
      setSubmitError('')
      if (initialPartnerId) {
        setSelectedPartnerId(initialPartnerId)
      }
    }
  }

  useEffect(() => {
    if (!opened) return
    const timer = window.setTimeout(() => {
      void loadDebtors(search)
    }, search.trim() ? 150 : 0)
    return () => window.clearTimeout(timer)
  }, [opened, search, loadDebtors])

  useEffect(() => {
    if (!opened || !initialPartnerId) return
    const timer = window.setTimeout(() => {
      void loadDetail(initialPartnerId)
    }, 0)
    return () => window.clearTimeout(timer)
  }, [opened, initialPartnerId, loadDetail])

  const orgOptions = useMemo(() => {
    if (!detail) return []
    const map = new Map<string, { title: string; due: number }>()
    for (const item of detail.openItems) {
      const prev = map.get(item.orgId)
      map.set(item.orgId, {
        title: item.organization,
        due: roundMoney((prev?.due ?? 0) + item.due),
      })
    }
    return [...map.entries()].map(([id, info]) => ({
      value: id,
      label: `${info.title} (борг ${formatPosMoney(info.due)} ₴)`,
      due: info.due,
    }))
  }, [detail])

  const orgOpenItems = useMemo(
    () => (detail ? detail.openItems.filter((i) => i.orgId === selectedOrgId) : []),
    [detail, selectedOrgId],
  )

  const repayableOrgItems = useMemo(
    () => orgOpenItems.filter((i) => i.itemKind !== 'dntrade'),
    [orgOpenItems],
  )

  const maxRepayable = useMemo(() => {
    if (selectedItemKey === 'auto') {
      return roundMoney(repayableOrgItems.reduce((s, i) => s + i.due, 0))
    }
    const found = repayableOrgItems.find((i) => `${i.itemKind}:${i.itemId}` === selectedItemKey)
    return found ? found.due : 0
  }, [repayableOrgItems, selectedItemKey])

  const matchingRegister = useMemo(() => {
    if (!selectedOrgId) return activeRegister
    if (activeRegister && activeRegister.orgId === selectedOrgId && activeRegister.enabled) return activeRegister
    return (
      allRegisters.find((r) => r.orgId === selectedOrgId && r.activeInPos && r.enabled) ??
      allRegisters.find((r) => r.orgId === selectedOrgId && r.enabled) ??
      null
    )
  }, [activeRegister, allRegisters, selectedOrgId])

  const clampedAmount = Math.min(maxRepayable, toPosMoney(amount))
  const cashAmount = payMode === 'cash' ? clampedAmount : payMode === 'card' ? 0 : Math.min(clampedAmount, Math.max(0, roundMoney(mixedCash)))
  const cardAmount = payMode === 'card' ? clampedAmount : payMode === 'cash' ? 0 : roundMoney(Math.max(0, clampedAmount - cashAmount))

  const handleSelectOrg = (nextOrgId: string | null) => {
    setSelectedOrgId(nextOrgId)
    setSelectedItemKey('auto')
    setMixedDraft(null)
    const due = nextOrgId && detail
      ? roundMoney(
          detail.openItems
            .filter((i) => i.orgId === nextOrgId && i.itemKind !== 'dntrade')
            .reduce((s, i) => s + i.due, 0),
        )
      : 0
    setAmount(due)
    setMixedCash(roundMoney(due / 2))
  }

  const handleSelectItem = (key: string) => {
    setSelectedItemKey(key)
    setMixedDraft(null)
    if (key === 'auto') {
      const total = roundMoney(repayableOrgItems.reduce((s, i) => s + i.due, 0))
      setAmount(total)
      setMixedCash(roundMoney(total / 2))
    } else {
      const found = repayableOrgItems.find((i) => `${i.itemKind}:${i.itemId}` === key)
      if (found) {
        setAmount(found.due)
        setMixedCash(roundMoney(found.due / 2))
      }
    }
  }

  const handleRepay = async () => {
    if (!selectedPartnerId || !selectedOrgId || clampedAmount <= 0 || submitting || !canPay) return
    setSubmitting(true)
    setSubmitError('')
    try {
      const [itemKind, itemId] = selectedItemKey === 'auto' ? [null, null] : selectedItemKey.split(':')
      const res = await withCsrf((headers) =>
        repayPosDebt(headers, selectedPartnerId, {
          id: repayId,
          orgId: selectedOrgId,
          storeId,
          registerId: matchingRegister?.id ?? null,
          cashAmount,
          cardAmount,
          issueFiscalReceipt: issueFiscal && Boolean(matchingRegister),
          cashAccountId: cashAmount > 0 ? matchingRegister?.cashAccountId ?? null : null,
          bankAccountId: cardAmount > 0 ? matchingRegister?.bankAccountId ?? null : null,
          targetDocumentId: itemKind === 'invoice' ? itemId : null,
          targetOpeningId: itemKind === 'opening' ? itemId : null,
          note: note.trim() || null,
        }),
      )
      if (!res.data) {
        const msg = problemMessage(res.error, 'Не вдалося записати оплату боргу.')
        setSubmitError(msg)
        notifyError(msg)
        return
      }
      setLastRepayment(res.data)
      if (res.data.fiscalReceipt?.fiscalCode) {
        notifySuccess(`Оплату боргу прийнято (${formatPosMoney(res.data.totalAmount)} ₴) · Чек ${res.data.fiscalReceipt.fiscalCode}`)
      } else if (res.data.fiscalError) {
        notifyError('Оплату боргу збережено, але фіскальний чек не створився. Спробуйте повторити.')
      } else {
        notifySuccess(`Оплату боргу прийнято: ${formatPosMoney(res.data.totalAmount)} ₴.`)
      }
      onRepaid()
      await Promise.all([loadDebtors(search), loadDetail(selectedPartnerId)])
    } catch {
      const msg = 'Зник зв’язок. Спробуйте ще раз.'
      setSubmitError(msg)
      notifyError(msg)
    } finally {
      setSubmitting(false)
    }
  }

  const handleRetryFiscal = async (repaymentId: string) => {
    if (retryingId) return
    setRetryingId(repaymentId)
    try {
      const res = await withCsrf((headers) => retryPosRepaymentFiscalize(headers, repaymentId))
      if (res.data) {
        if (lastRepayment?.id === repaymentId) setLastRepayment(res.data)
        if (selectedPartnerId) await loadDetail(selectedPartnerId)
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Фіскальний чек видано: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(`Не вдалося видати чек: ${res.data.fiscalError}`)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося видати фіскальний чек. Спробуйте ще раз.'))
      }
    } finally {
      setRetryingId(null)
    }
  }

  const totalDebtAll = useMemo(() => roundMoney(debtors.reduce((s, d) => s + d.totalDebt, 0)), [debtors])

  return (
    <Modal
      className="pos-modal"
      opened={opened}
      onClose={onClose}
      title={
        <Group gap="xs">
          <IconWallet size={18} />
          <Text fw={700} size="sm">Борги клієнтів</Text>
          {isSuperuser && debtors.length > 0 ? (
            <TableChip tone="warning" value={`Клієнтів із боргом: ${debtors.length} · ${formatPosMoney(totalDebtAll)} ₴`} />
          ) : null}
        </Group>
      }
      size="min(820px, 94vw)"
      radius="lg"
      centered
    >
      <div className="pos-debt-layout">
        {/* Left: Debtors directory */}
        <div className="pos-debt-left">
          <Group gap={6} mb="xs" wrap="nowrap">
            <TextInput
              size="xs"
              style={{ flex: 1 }}
              placeholder="Пошук за ім’ям або телефоном…"
              leftSection={<IconSearch size={14} />}
              rightSection={search ? <CloseButton size="xs" onClick={() => setSearch('')} /> : null}
              value={search}
              onChange={(e) => setSearch(e.currentTarget.value)}
            />
            <Tooltip label="Оновити список">
              <ActionIcon size="sm" variant="default" loading={loadingDebtors} onClick={() => void loadDebtors(search)}>
                <IconRefresh size={14} />
              </ActionIcon>
            </Tooltip>
          </Group>

          <div className="pos-debt-list">
            {needsSearch ? (
              <Text size="xs" c="dimmed" p="md">Введіть щонайменше 3 літери імені або цифри телефону клієнта.</Text>
            ) : loadingDebtors && debtors.length === 0 ? (
              <Text size="xs" c="dimmed" p="sm">Завантаження списку…</Text>
            ) : debtors.length === 0 ? (
              <Text size="xs" c="dimmed" p="sm">
                {search.trim() ? 'За цим запитом нікого не знайдено.' : 'Боргів у клієнтів немає.'}
              </Text>
            ) : (
              debtors.map((d) => (
                <button
                  key={d.partnerId}
                  type="button"
                  className="pos-debt-row"
                  data-active={selectedPartnerId === d.partnerId || undefined}
                  onClick={() => {
                    setSelectedPartnerId(d.partnerId)
                    setLastRepayment(null)
                    void loadDetail(d.partnerId)
                  }}
                >
                  <div style={{ minWidth: 0 }}>
                    <div className="pos-debt-name">{d.partnerTitle}</div>
                    <div className="pos-debt-meta">
                      {d.phone || 'Без телефону'} · Покупок: {d.openItemsCount}
                      {d.oldestDay ? ` · з ${formatPosDateTime(d.oldestDay, null)}` : ''}
                    </div>
                  </div>
                  <div className="pos-debt-amount">{formatPosMoney(d.totalDebt)} ₴</div>
                </button>
              ))
            )}
          </div>
        </div>

        {/* Right: Selected partner debt & repayment form */}
        <div className="pos-debt-right">
          {!selectedPartnerId ? (
            <div className="pos-debt-empty">
              <IconWallet size={30} stroke={1.4} />
              <Text size="sm" fw={600} mt={6}>Оберіть клієнта зліва</Text>
              <Text size="xs" c="dimmed">
                Тут показані всі неоплачені покупки — можна прийняти оплату повністю або частинами.
              </Text>
            </div>
          ) : loadingDetail && !detail ? (
            <Text size="xs" c="dimmed" p="md">Завантаження боргів клієнта…</Text>
          ) : detail ? (
            <Stack gap="sm">
              <div className="pos-debt-client-head">
                <div>
                  <Text fw={700} size="sm">{detail.client.title}</Text>
                  <Text size="xs" c="dimmed">
                    {detail.client.phone || 'Без телефону'}
                    {detail.client.discountPercent > 0 ? ` · Знижка ${detail.client.discountPercent}%` : ''}
                  </Text>
                </div>
                <div style={{ textAlign: 'right' }}>
                  <Text size="xs" c="dimmed">Загальний борг</Text>
                  <Text fw={700} size="md" c={detail.client.totalDebt > 0 ? 'red.7' : 'brand.8'} ff="monospace">
                    {formatPosMoney(detail.client.totalDebt)} ₴
                  </Text>
                </div>
              </div>

              {lastRepayment ? (
                <Alert color="brand" variant="light" p="xs" title={`Оплату боргу ${lastRepayment.number} прийнято`}>
                  <Stack gap={6}>
                    <Text size="xs">
                      Сплачено: <strong>{formatPosMoney(lastRepayment.totalAmount)} ₴</strong>
                      {lastRepayment.fiscalReceipt?.fiscalCode ? ` · Фіскальний чек № ${lastRepayment.fiscalReceipt.fiscalCode}` : ''}
                    </Text>
                    {lastRepayment.fiscalError ? (
                      <Text size="xs" c="orange.8">{lastRepayment.fiscalError}</Text>
                    ) : null}
                    <Group gap={6} wrap="wrap">
                      <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={13} />} onClick={() => void printDebtRepaymentReceipt(lastRepayment, '58mm')}>
                        58 мм
                      </Button>
                      <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={13} />} onClick={() => void printDebtRepaymentReceipt(lastRepayment, '80mm')}>
                        80 мм
                      </Button>
                      {(() => {
                        const { dpsUrl, checkboxUrl, fallbackUrl } = resolveFiscalReceiptLinks(lastRepayment.fiscalReceipt, {
                          day: lastRepayment.day,
                          createdAt: lastRepayment.createdAt,
                          total: lastRepayment.totalAmount,
                        })
                        if (dpsUrl || checkboxUrl || fallbackUrl) {
                          return (
                            <>
                              {dpsUrl ? (
                                <Button
                                  component="a"
                                  href={dpsUrl}
                                  target="_blank"
                                  rel="noreferrer"
                                  size="compact-xs"
                                  variant="light"
                                  color="teal"
                                  rightSection={<IconExternalLink size={12} />}
                                >
                                  Перевірити в ДПС
                                </Button>
                              ) : null}
                              {checkboxUrl ? (
                                <Button
                                  component="a"
                                  href={checkboxUrl}
                                  target="_blank"
                                  rel="noreferrer"
                                  size="compact-xs"
                                  variant="default"
                                  rightSection={<IconExternalLink size={12} />}
                                >
                                  Чек Checkbox
                                </Button>
                              ) : !dpsUrl && fallbackUrl ? (
                                <Button
                                  component="a"
                                  href={fallbackUrl}
                                  target="_blank"
                                  rel="noreferrer"
                                  size="compact-xs"
                                  variant="default"
                                  rightSection={<IconExternalLink size={12} />}
                                >
                                  Відкрити чек
                                </Button>
                              ) : null}
                            </>
                          )
                        }
                        if (canPay && !lastRepayment.fiscalReceipt?.fiscalCode && (lastRepayment.issueFiscalReceipt || lastRepayment.fiscalError)) {
                          return (
                            <Button
                              size="compact-xs"
                              color="orange"
                              variant="light"
                              loading={retryingId === lastRepayment.id}
                              onClick={() => void handleRetryFiscal(lastRepayment.id)}
                            >
                              Повторити в ДПС
                            </Button>
                          )
                        }
                        return null
                      })()}
                    </Group>
                  </Stack>
                </Alert>
              ) : null}

              {detail.openItems.length === 0 ? (
                <Alert color="brand" variant="light" p="xs">
                  <Text size="xs">У цього клієнта боргів немає — усе оплачено.</Text>
                </Alert>
              ) : (
                <div className="pos-debt-form-card">
                  <Stack gap="xs">
                    {orgOptions.length > 1 ? (
                      <Select
                        size="xs"
                        label="ФОП / продавець"
                        data={orgOptions}
                        value={selectedOrgId}
                        onChange={handleSelectOrg}
                        allowDeselect={false}
                      />
                    ) : orgOptions[0] ? (
                      <Text size="xs" c="dimmed">
                        ФОП: <strong>{orgOptions[0].label}</strong>
                      </Text>
                    ) : null}

                    {/* Open documents table */}
                    <div className="pos-debt-items-list">
                      {repayableOrgItems.length > 0 ? (
                        <button
                          type="button"
                          className="pos-debt-doc-row"
                          data-active={selectedItemKey === 'auto' || undefined}
                          onClick={() => handleSelectItem('auto')}
                        >
                          <div>
                            <strong>Автоматично (від найдавнішого боргу)</strong>
                            <small>Закриє найстаріші покупки ({repayableOrgItems.length} шт.)</small>
                          </div>
                          <span className="pos-debt-doc-due">
                            {formatPosMoney(repayableOrgItems.reduce((s, i) => s + i.due, 0))} ₴
                          </span>
                        </button>
                      ) : null}
                      {orgOpenItems.map((item) => {
                        const key = `${item.itemKind}:${item.itemId}`
                        const isDnTrade = item.itemKind === 'dntrade'
                        return (
                          <button
                            key={key}
                            type="button"
                            className="pos-debt-doc-row"
                            disabled={isDnTrade}
                            data-active={!isDnTrade && selectedItemKey === key || undefined}
                            onClick={() => { if (!isDnTrade) handleSelectItem(key) }}
                          >
                            <div>
                              <Group gap={6}>
                                {isSuperuser && item.itemKind === 'invoice' ? (
                                  <DocumentLink id={item.itemId} onClick={(e) => e.stopPropagation()}>
                                    {item.number}
                                  </DocumentLink>
                                ) : (
                                  <strong>{item.number}</strong>
                                )}
                                {isDnTrade ? <TableChip tone="source" value="DNTrade" /> : null}
                                <Text size="xs" c="dimmed">{formatPosDateTime(item.day, null)}</Text>
                              </Group>
                              <small>
                                {isDnTrade
                                  ? 'Борг із DNTrade — для погашення проведіть оплату в DNTrade або звірку в обліку'
                                  : `Сума ${formatPosMoney(item.total)} ₴ · Сплачено ${formatPosMoney(item.paid)} ₴`}
                              </small>
                            </div>
                            <span className="pos-debt-doc-due">{formatPosMoney(item.due)} ₴</span>
                          </button>
                        )
                      })}
                    </div>

                    <Group align="flex-end" gap="xs" wrap="wrap">
                      <NumberInput
                        size="xs"
                        hideControls
                        style={{ flex: '1 1 150px' }}
                        label="Сума оплати"
                        min={0.01}
                        max={maxRepayable}
                        allowNegative={false}
                        decimalScale={2}
                        suffix=" ₴"
                        value={amount}
                        onChange={(v) => {
                          setAmount(v)
                          setMixedDraft(null)
                          if (payMode === 'mixed') setMixedCash(roundMoney(Math.min(maxRepayable, toPosMoney(v)) / 2))
                        }}
                      />
                      <Button size="compact-xs" variant="default" onClick={() => { setAmount(maxRepayable); setMixedDraft(null); setMixedCash(roundMoney(maxRepayable / 2)) }}>
                        Весь борг ({formatPosMoney(maxRepayable)} ₴)
                      </Button>
                      <Button size="compact-xs" variant="default" onClick={() => { const h = roundMoney(maxRepayable / 2); setAmount(h); setMixedDraft(null); setMixedCash(roundMoney(h / 2)) }}>
                        50%
                      </Button>
                    </Group>

                    <SegmentedControl
                      size="xs"
                      fullWidth
                      value={payMode}
                      onChange={(v) => {
                        const next = v as PayMode
                        setPayMode(next)
                        setMixedDraft(null)
                        if (next === 'mixed') setMixedCash(roundMoney(clampedAmount / 2))
                      }}
                      data={[
                        { value: 'cash', label: 'Готівка' },
                        { value: 'card', label: 'Картка' },
                        { value: 'mixed', label: 'Змішана' },
                      ]}
                    />

                    {payMode === 'mixed' ? (
                      <Group grow gap="xs">
                        <NumberInput
                          size="xs"
                          label="Готівка"
                          min={0}
                          max={clampedAmount}
                          allowNegative={false}
                          decimalScale={2}
                          suffix=" ₴"
                          value={mixedDraft?.field === 'cash' ? mixedDraft.value : cashAmount}
                          onChange={(v) => {
                            setMixedDraft({ field: 'cash', value: v })
                            setMixedCash(Math.min(clampedAmount, toPosMoney(v)))
                          }}
                          onBlur={() => setMixedDraft(null)}
                        />
                        <NumberInput
                          size="xs"
                          label="Картка"
                          min={0}
                          max={clampedAmount}
                          allowNegative={false}
                          decimalScale={2}
                          suffix=" ₴"
                          value={mixedDraft?.field === 'card' ? mixedDraft.value : cardAmount}
                          onChange={(v) => {
                            setMixedDraft({ field: 'card', value: v })
                            const c = Math.min(clampedAmount, toPosMoney(v))
                            setMixedCash(roundMoney(Math.max(0, clampedAmount - c)))
                          }}
                          onBlur={() => setMixedDraft(null)}
                        />
                      </Group>
                    ) : null}

                    <TextInput
                      size="xs"
                      label="Коментар (необов’язково)"
                      placeholder="Напр.: частина оплати за добрива…"
                      maxLength={500}
                      value={note}
                      onChange={(e) => setNote(e.currentTarget.value)}
                    />

                    <Switch
                      size="xs"
                      checked={issueFiscal && Boolean(matchingRegister)}
                      disabled={!matchingRegister}
                      onChange={(e) => setIssueFiscal(e.currentTarget.checked)}
                      label={
                        matchingRegister
                          ? `Видати фіскальний чек (${matchingRegister.label})`
                          : 'Для цього ФОПа ПРРО не підключено'
                      }
                    />

                    {submitError ? (
                      <Alert color="red" variant="light" p="xs">
                        <Text size="xs">{submitError}</Text>
                      </Alert>
                    ) : null}

                    <Group justify="flex-end" gap="xs" mt={4}>
                      <Button size="xs" variant="default" disabled={submitting} onClick={onClose}>
                        Закрити
                      </Button>
                      <Button
                        size="xs"
                        leftSection={<IconCheck size={14} />}
                        loading={submitting}
                        disabled={!canPay || clampedAmount <= 0 || !selectedOrgId}
                        onClick={() => void handleRepay()}
                      >
                        Прийняти оплату ({formatPosMoney(clampedAmount)} ₴)
                      </Button>
                    </Group>
                  </Stack>
                </div>
              )}

              {/* Recent repayments history */}
              {detail.recentRepayments.length > 0 ? (
                <div>
                  <Text size="xs" fw={700} c="dimmed" mb={6}>
                    Історія оплат боргу ({detail.recentRepayments.length})
                  </Text>
                  <Stack gap={6}>
                    {detail.recentRepayments.slice(0, 6).map((rep) => (
                      <div key={rep.id} className="pos-debt-history-row">
                        <div>
                          <Group gap={6}>
                            <Text size="xs" fw={700} ff="monospace">{rep.number}</Text>
                            <Text size="xs" c="dimmed">{formatPosDateTime(rep.day, rep.createdAt)}</Text>
                            {rep.fiscalReceipt?.fiscalCode ? (
                              <TableChip tone="success" value={`Чек ${rep.fiscalReceipt.fiscalCode}`} />
                            ) : rep.fiscalError ? (
                              <TableChip tone="warning" value="Чек не видано" />
                            ) : null}
                          </Group>
                          <Text size="xs" c="dimmed">
                            {rep.cashAmount > 0 ? `Готівка ${formatPosMoney(rep.cashAmount)} ₴` : ''}
                            {rep.cashAmount > 0 && rep.cardAmount > 0 ? ' + ' : ''}
                            {rep.cardAmount > 0 ? `Картка ${formatPosMoney(rep.cardAmount)} ₴` : ''}
                            {rep.allocations.length > 0 ? ` · ${rep.allocations.map((a) => a.number).join(', ')}` : ''}
                          </Text>
                        </div>
                        <Group gap={4} wrap="nowrap">
                          <Text size="xs" fw={700} ff="monospace">{formatPosMoney(rep.totalAmount)} ₴</Text>
                          <Button size="compact-xs" variant="default" onClick={() => void printDebtRepaymentReceipt(rep, '58mm')}>
                            58 мм
                          </Button>
                          {(() => {
                            const { dpsUrl, checkboxUrl, fallbackUrl } = resolveFiscalReceiptLinks(rep.fiscalReceipt, {
                              day: rep.day,
                              createdAt: rep.createdAt,
                              total: rep.totalAmount,
                            })
                            const linkUrl = dpsUrl ?? fallbackUrl ?? checkboxUrl
                            if (linkUrl) {
                              return (
                                <Button
                                  component="a"
                                  href={linkUrl}
                                  target="_blank"
                                  rel="noreferrer"
                                  size="compact-xs"
                                  variant="subtle"
                                  color="teal"
                                  rightSection={<IconExternalLink size={12} />}
                                >
                                  {dpsUrl ? 'ДПС' : 'Чек'}
                                </Button>
                              )
                            }
                            if (canPay && !rep.fiscalReceipt?.fiscalCode && (rep.issueFiscalReceipt || rep.fiscalError)) {
                              return (
                                <Button
                                  size="compact-xs"
                                  variant="light"
                                  color="orange"
                                  loading={retryingId === rep.id}
                                  onClick={() => void handleRetryFiscal(rep.id)}
                                >
                                  Повторити в ДПС
                                </Button>
                              )
                            }
                            return null
                          })()}
                        </Group>
                      </div>
                    ))}
                  </Stack>
                </div>
              ) : null}
            </Stack>
          ) : null}
        </div>
      </div>
    </Modal>
  )
}
