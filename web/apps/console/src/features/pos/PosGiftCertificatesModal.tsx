import {
  ActionIcon,
  Alert,
  Button,
  CloseButton,
  Group,
  Modal,
  NumberInput,
  SegmentedControl,
  Stack,
  Switch,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import {
  IconCheck,
  IconExternalLink,
  IconGift,
  IconPrinter,
  IconRefresh,
  IconSearch,
  IconX,
} from '@tabler/icons-react'
import { useCallback, useEffect, useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  cancelPosCertificate,
  listPosCertificates,
  retryPosCertificateFiscalize,
  sellPosCertificate,
  type PosClient,
  type PosGiftCertificate,
  type PosGiftCertificatesPage,
  type PosRegisterContext,
} from './posApi'
import {
  formatPosDateTime,
  formatPosMoney,
  printGiftCertificateReceipt,
  resolveFiscalReceiptLinks,
} from './posPrint'
import { toPosMoney } from './posNumberInput'

type PayMode = 'cash' | 'card' | 'mixed'

function addMonthsIso(months: number): string {
  const dt = new Date()
  dt.setMonth(dt.getMonth() + months)
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(dt)
}

function roundMoney(v: number): number {
  return Math.round((v + Number.EPSILON) * 100) / 100
}

type PosGiftCertificatesModalProps = {
  opened: boolean
  orgId: string | null
  storeId: string | null
  register: PosRegisterContext | null
  selectedClient: PosClient | null
  canSell: boolean
  canCancel: boolean
  onClose: () => void
  onSold: () => void
  onApplyToCart: (cert: PosGiftCertificate) => void
}

export function PosGiftCertificatesModal({
  opened,
  orgId,
  storeId,
  register,
  selectedClient,
  canSell,
  canCancel,
  onClose,
  onSold,
  onApplyToCart,
}: PosGiftCertificatesModalProps) {
  const [tab, setTab] = useState<'sell' | 'registry'>('sell')

  // Sell form
  const [certId, setCertId] = useState(() => crypto.randomUUID())
  const [nominal, setNominal] = useState<number | string>(1000)
  const [code, setCode] = useState('')
  const [payMode, setPayMode] = useState<PayMode>('cash')
  const [mixedCash, setMixedCash] = useState<number>(500)
  const [mixedDraft, setMixedDraft] = useState<{ field: 'cash' | 'card'; value: number | string } | null>(null)
  const [expiresOn, setExpiresOn] = useState(() => addMonthsIso(6))
  const [buyerName, setBuyerName] = useState('')
  const [buyerPhone, setBuyerPhone] = useState('')
  const [recipientName, setRecipientName] = useState('')
  const [recipientPhone, setRecipientPhone] = useState('')
  const [note, setNote] = useState('')
  const [issueFiscal, setIssueFiscal] = useState(true)
  const [submitting, setSubmitting] = useState(false)
  const [submitError, setSubmitError] = useState('')
  const [soldCert, setSoldCert] = useState<PosGiftCertificate | null>(null)

  // Registry
  const [listQuery, setListQuery] = useState('')
  const [listStatus, setListStatus] = useState<'all' | 'active' | 'redeemed' | 'expired' | 'cancelled'>('all')
  const [registry, setRegistry] = useState<PosGiftCertificatesPage | null>(null)
  const [loadingList, setLoadingList] = useState(false)
  const [busyId, setBusyId] = useState<string | null>(null)

  const loadRegistry = useCallback(async () => {
    setLoadingList(true)
    try {
      const res = await listPosCertificates({ q: listQuery, status: listStatus })
      if (res.data) setRegistry(res.data)
    } finally {
      setLoadingList(false)
    }
  }, [listQuery, listStatus])

  const [prevOpened, setPrevOpened] = useState(false)
  if (opened !== prevOpened) {
    setPrevOpened(opened)
    if (opened) {
      setSubmitError('')
      setSoldCert(null)
      setCertId(crypto.randomUUID())
      setBuyerName(selectedClient?.title ?? '')
      setBuyerPhone(selectedClient?.phone ?? '')
    }
  }

  useEffect(() => {
    if (!opened) return
    const timer = window.setTimeout(() => void loadRegistry(), tab === 'registry' && listQuery.trim() ? 180 : 0)
    return () => window.clearTimeout(timer)
  }, [opened, tab, listQuery, listStatus, loadRegistry])

  const normalizedNominal = toPosMoney(nominal)
  const cashAmount = payMode === 'cash' ? normalizedNominal : payMode === 'card' ? 0 : Math.min(normalizedNominal, Math.max(0, roundMoney(mixedCash)))
  const cardAmount = payMode === 'card' ? normalizedNominal : payMode === 'cash' ? 0 : roundMoney(Math.max(0, normalizedNominal - cashAmount))

  const handleSell = async () => {
    if (!orgId || !storeId || normalizedNominal <= 0 || submitting || !canSell) return
    setSubmitting(true)
    setSubmitError('')
    try {
      const res = await withCsrf((headers) =>
        sellPosCertificate(headers, {
          id: certId,
          code: code.trim() || null,
          nominalAmount: normalizedNominal,
          orgId,
          storeId,
          registerId: register?.id ?? null,
          cashAmount,
          cardAmount,
          issueFiscalReceipt: issueFiscal && Boolean(register?.enabled),
          cashAccountId: cashAmount > 0 ? register?.cashAccountId ?? null : null,
          bankAccountId: cardAmount > 0 ? register?.bankAccountId ?? null : null,
          buyerPartnerId: selectedClient?.id ?? null,
          buyerName: buyerName.trim() || null,
          buyerPhone: buyerPhone.trim() || null,
          recipientName: recipientName.trim() || null,
          recipientPhone: recipientPhone.trim() || null,
          expiresOn: expiresOn || null,
          note: note.trim() || null,
        }),
      )
      if (!res.data) {
        const msg = problemMessage(res.error, 'Не вдалося оформити продаж сертифіката.')
        setSubmitError(msg)
        notifyError(msg)
        return
      }
      setSoldCert(res.data)
      setCertId(crypto.randomUUID())
      setCode('')
      setRecipientName('')
      setRecipientPhone('')
      setNote('')
      notifySuccess(`Подарунковий сертифікат ${res.data.code} на ${formatPosMoney(res.data.nominalAmount)} ₴ продано!`)
      onSold()
      await loadRegistry()
    } catch {
      const msg = 'Немає зв’язку із сервером.'
      setSubmitError(msg)
      notifyError(msg)
    } finally {
      setSubmitting(false)
    }
  }

  const handleRetryFiscal = async (id: string) => {
    if (busyId) return
    setBusyId(id)
    try {
      const res = await withCsrf((headers) => retryPosCertificateFiscalize(headers, id))
      if (res.data) {
        if (soldCert?.id === id) setSoldCert(res.data)
        await loadRegistry()
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Чек фіскалізовано в ДПС: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(`Не вдалося передати чек у ДПС: ${res.data.fiscalError}`)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося передати чек у ДПС.'))
      }
    } finally {
      setBusyId(null)
    }
  }

  const handleCancelCert = async (cert: PosGiftCertificate) => {
    if (busyId) return
    setBusyId(cert.id)
    try {
      const res = await withCsrf((headers) => cancelPosCertificate(headers, cert.id))
      if (!res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося скасувати сертифікат.'))
        return
      }
      notifySuccess(`Сертифікат ${cert.code} скасовано.`)
      await loadRegistry()
    } finally {
      setBusyId(null)
    }
  }

  return (
    <Modal
      className="pos-modal"
      opened={opened}
      onClose={onClose}
      title={
        <Group gap="xs">
          <IconGift size={18} />
          <Text fw={700} size="sm">Подарункові сертифікати</Text>
          {registry ? (
            <TableChip tone="success" value={`Активних: ${registry.activeCount} · ${formatPosMoney(registry.activeRemainingTotal)} ₴`} />
          ) : null}
        </Group>
      }
      size={tab === 'registry' ? 'min(680px, 94vw)' : 'min(540px, 94vw)'}
      radius="lg"
      centered
    >
      <Stack gap="xs">
        <SegmentedControl
          fullWidth
          size="xs"
          value={tab}
          onChange={(v) => setTab(v as 'sell' | 'registry')}
          data={[
            { value: 'sell', label: 'Продати сертифікат' },
            { value: 'registry', label: `Усі сертифікати (${registry?.items.length ?? 0})` },
          ]}
        />

        {tab === 'sell' ? (
          <Stack gap="xs">
            {soldCert ? (
              <Alert color="brand" variant="light" title={`Сертифікат ${soldCert.code} оформлено`}>
                <Stack gap={6}>
                  <Text size="xs">
                    Сума: <strong>{formatPosMoney(soldCert.nominalAmount)} ₴</strong>
                    {soldCert.expiresOn ? ` · Дійсний до ${formatPosDateTime(soldCert.expiresOn, null)}` : ' · Безстроковий'}
                    {soldCert.fiscalReceipt?.fiscalCode ? ` · Фіскальний чек № ${soldCert.fiscalReceipt.fiscalCode}` : ''}
                  </Text>
                  {soldCert.fiscalError ? <Text size="xs" c="orange.8">{soldCert.fiscalError}</Text> : null}
                  <Group gap={6} wrap="wrap">
                    <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={13} />} onClick={() => void printGiftCertificateReceipt(soldCert, '58mm')}>
                      58 мм
                    </Button>
                    <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={13} />} onClick={() => void printGiftCertificateReceipt(soldCert, '80mm')}>
                      80 мм
                    </Button>
                    {(() => {
                      const { dpsUrl, checkboxUrl, fallbackUrl } = resolveFiscalReceiptLinks(soldCert.fiscalReceipt, {
                        day: soldCert.issuedDay,
                        createdAt: soldCert.createdAt,
                        total: soldCert.nominalAmount,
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
                      if (canSell && soldCert.status !== 'cancelled' && !soldCert.fiscalReceipt?.fiscalCode && (soldCert.issueFiscalReceipt || soldCert.fiscalError)) {
                        return (
                          <Button
                            size="compact-xs"
                            color="orange"
                            variant="light"
                            loading={busyId === soldCert.id}
                            onClick={() => void handleRetryFiscal(soldCert.id)}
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

            <div className="pos-shift-panel">
              <Stack gap="xs">
                <Group gap={6} wrap="wrap" align="flex-end">
                  <NumberInput
                    size="xs"
                    hideControls
                    style={{ flex: '1 1 140px' }}
                    label="Сума, грн"
                    min={1}
                    max={1000000}
                    allowNegative={false}
                    decimalScale={2}
                    suffix=" ₴"
                    value={nominal}
                    onChange={(v) => {
                      setNominal(v)
                      setMixedDraft(null)
                      if (payMode === 'mixed') setMixedCash(roundMoney(toPosMoney(v) / 2))
                    }}
                  />
                  {[500, 1000, 2000, 3000, 5000].map((val) => (
                    <Button
                      key={val}
                      size="compact-xs"
                      variant={normalizedNominal === val ? 'filled' : 'default'}
                      color="dark"
                      onClick={() => {
                        setNominal(val)
                        setMixedDraft(null)
                        if (payMode === 'mixed') setMixedCash(roundMoney(val / 2))
                      }}
                    >
                      {val.toLocaleString('uk-UA')} ₴
                    </Button>
                  ))}
                </Group>

                <Group grow align="flex-start" gap="xs">
                  <TextInput
                    size="xs"
                    label="Код / штрихкод сертифіката"
                    placeholder="Не заповнюйте — код створиться сам"
                    maxLength={64}
                    value={code}
                    onChange={(e) => setCode(e.currentTarget.value)}
                  />
                  <AppDateInput
                    size="xs"
                    label="Дійсний до"
                    value={expiresOn}
                    onChange={setExpiresOn}
                  />
                </Group>

                <Group gap={5} wrap="wrap">
                  <Text size="xs" c="dimmed">Термін:</Text>
                  <Button size="compact-xs" variant="default" onClick={() => setExpiresOn(addMonthsIso(3))}>3 міс.</Button>
                  <Button size="compact-xs" variant="default" onClick={() => setExpiresOn(addMonthsIso(6))}>6 міс.</Button>
                  <Button size="compact-xs" variant="default" onClick={() => setExpiresOn(addMonthsIso(12))}>1 рік</Button>
                  <Button size="compact-xs" variant={!expiresOn ? 'filled' : 'default'} color="dark" onClick={() => setExpiresOn('')}>Безстроковий</Button>
                </Group>

                <Group grow gap="xs">
                  <TextInput size="xs" label="Покупець (необов’язково)" placeholder="Ім’я та прізвище" value={buyerName} onChange={(e) => setBuyerName(e.currentTarget.value)} />
                  <TextInput size="xs" label="Телефон покупця" placeholder="+380 …" value={buyerPhone} onChange={(e) => setBuyerPhone(e.currentTarget.value)} />
                </Group>

                <Group grow gap="xs">
                  <TextInput size="xs" label="Кому дарують (необов’язково)" placeholder="Ім’я та прізвище" value={recipientName} onChange={(e) => setRecipientName(e.currentTarget.value)} />
                  <TextInput size="xs" label="Телефон отримувача" placeholder="+380 …" value={recipientPhone} onChange={(e) => setRecipientPhone(e.currentTarget.value)} />
                </Group>

                <SegmentedControl
                  size="xs"
                  fullWidth
                  value={payMode}
                  onChange={(v) => {
                    const next = v as PayMode
                    setPayMode(next)
                    setMixedDraft(null)
                    if (next === 'mixed') setMixedCash(roundMoney(normalizedNominal / 2))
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
                      max={normalizedNominal}
                      allowNegative={false}
                      decimalScale={2}
                      suffix=" ₴"
                      value={mixedDraft?.field === 'cash' ? mixedDraft.value : cashAmount}
                      onChange={(v) => {
                        setMixedDraft({ field: 'cash', value: v })
                        setMixedCash(Math.min(normalizedNominal, toPosMoney(v)))
                      }}
                      onBlur={() => setMixedDraft(null)}
                    />
                    <NumberInput
                      size="xs"
                      label="Картка"
                      min={0}
                      max={normalizedNominal}
                      allowNegative={false}
                      decimalScale={2}
                      suffix=" ₴"
                      value={mixedDraft?.field === 'card' ? mixedDraft.value : cardAmount}
                      onChange={(v) => {
                        setMixedDraft({ field: 'card', value: v })
                        const c = Math.min(normalizedNominal, toPosMoney(v))
                        setMixedCash(roundMoney(Math.max(0, normalizedNominal - c)))
                      }}
                      onBlur={() => setMixedDraft(null)}
                    />
                  </Group>
                ) : null}

                <TextInput
                  size="xs"
                  label="Примітка (необов’язково)"
                  placeholder="Напр.: подарунок на день народження"
                  maxLength={300}
                  value={note}
                  onChange={(e) => setNote(e.currentTarget.value)}
                />

                <Switch
                  size="xs"
                  checked={issueFiscal && Boolean(register?.enabled)}
                  disabled={!register?.enabled}
                  onChange={(e) => setIssueFiscal(e.currentTarget.checked)}
                  label={register?.enabled ? `Видати фіскальний чек (${register.label})` : 'ПРРО вимкнено'}
                />

                {submitError ? (
                  <Alert color="red" variant="light" p="xs">
                    <Text size="xs">{submitError}</Text>
                  </Alert>
                ) : null}

                <Group justify="flex-end" gap="xs" mt={4}>
                  <Button size="xs" variant="default" disabled={submitting} onClick={onClose}>
                    Скасувати
                  </Button>
                  <Button
                    size="xs"
                    leftSection={<IconCheck size={14} />}
                    loading={submitting}
                    disabled={!canSell || normalizedNominal <= 0 || !orgId || !storeId}
                    onClick={() => void handleSell()}
                  >
                    Продати ({formatPosMoney(normalizedNominal)} ₴)
                  </Button>
                </Group>
              </Stack>
            </div>
          </Stack>
        ) : (
          <Stack gap="xs">
            <Group gap="xs" wrap="wrap">
              <TextInput
                size="xs"
                style={{ flex: '1 1 180px' }}
                placeholder="Пошук за кодом, покупцем, отримувачем або телефоном…"
                leftSection={<IconSearch size={14} />}
                rightSection={listQuery ? <CloseButton size="xs" onClick={() => setListQuery('')} /> : null}
                value={listQuery}
                onChange={(e) => setListQuery(e.currentTarget.value)}
              />
              <SegmentedControl
                size="xs"
                value={listStatus}
                onChange={(v) => setListStatus(v as 'all' | 'active' | 'redeemed' | 'expired' | 'cancelled')}
                data={[
                  { value: 'all', label: 'Усі' },
                  { value: 'active', label: 'Активні' },
                  { value: 'redeemed', label: 'Використані' },
                  { value: 'expired', label: 'Прострочені' },
                ]}
              />
              <Tooltip label="Оновити">
                <ActionIcon size="sm" variant="default" loading={loadingList} onClick={() => void loadRegistry()}>
                  <IconRefresh size={14} />
                </ActionIcon>
              </Tooltip>
            </Group>

            {!registry || registry.items.length === 0 ? (
              <Text size="xs" c="dimmed" p="sm">Подарункових сертифікатів поки немає.</Text>
            ) : (
              <div className="pos-recent-list" style={{ maxHeight: 420, overflowY: 'auto' }}>
                {registry.items.map((cert) => {
                  const tone =
                    cert.status === 'active'
                      ? 'success'
                      : cert.status === 'redeemed'
                        ? 'neutral'
                        : cert.status === 'expired'
                          ? 'warning'
                          : 'danger'
                  const label =
                    cert.status === 'active'
                      ? 'Активний'
                      : cert.status === 'redeemed'
                        ? 'Використаний'
                        : cert.status === 'expired'
                          ? 'Прострочений'
                          : 'Скасований'
                  return (
                    <div key={cert.id} className="pos-debt-history-row">
                      <div style={{ minWidth: 0 }}>
                        <Group gap={6} wrap="wrap">
                          <Text size="xs" fw={700} ff="monospace">{cert.code}</Text>
                          <TableChip tone={tone} value={label} />
                          {cert.fiscalReceipt?.fiscalCode ? (
                            <TableChip tone="success" value={`Чек ${cert.fiscalReceipt.fiscalCode}`} />
                          ) : null}
                        </Group>
                        <Text size="xs" c="dimmed">
                          Видано {formatPosDateTime(cert.issuedDay, cert.createdAt)}
                          {cert.expiresOn ? ` · до ${formatPosDateTime(cert.expiresOn, null)}` : ' · безстроковий'}
                          {cert.recipientName ? ` · Для: ${cert.recipientName}` : cert.buyerName ? ` · Покупець: ${cert.buyerName}` : ''}
                        </Text>
                      </div>

                      <Group gap={6} wrap="nowrap">
                        <div style={{ textAlign: 'right' }}>
                          <Text size="xs" fw={700} ff="monospace">{formatPosMoney(cert.remainingAmount)} ₴</Text>
                          {cert.remainingAmount !== cert.nominalAmount ? (
                            <Text size="xs" c="dimmed" ff="monospace">з {formatPosMoney(cert.nominalAmount)} ₴</Text>
                          ) : null}
                        </div>
                        {cert.status === 'active' && cert.remainingAmount > 0 ? (
                          <Button
                            size="compact-xs"
                            onClick={() => {
                              onApplyToCart(cert)
                              onClose()
                            }}
                          >
                            Оплатити ним
                          </Button>
                        ) : null}
                        <Button size="compact-xs" variant="default" leftSection={<IconPrinter size={12} />} onClick={() => void printGiftCertificateReceipt(cert, '58mm')}>
                          58 мм
                        </Button>
                        {(() => {
                          const { dpsUrl, checkboxUrl, fallbackUrl } = resolveFiscalReceiptLinks(cert.fiscalReceipt, {
                            day: cert.issuedDay,
                            createdAt: cert.createdAt,
                            total: cert.nominalAmount,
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
                          if (canSell && cert.status !== 'cancelled' && !cert.fiscalReceipt?.fiscalCode && (cert.issueFiscalReceipt || cert.fiscalError)) {
                            return (
                              <Button
                                size="compact-xs"
                                color="orange"
                                variant="light"
                                loading={busyId === cert.id}
                                onClick={() => void handleRetryFiscal(cert.id)}
                              >
                                Повторити в ДПС
                              </Button>
                            )
                          }
                          return null
                        })()}
                        {canCancel && cert.status === 'active' && cert.remainingAmount === cert.nominalAmount ? (
                          <Tooltip label="Скасувати невикористаний сертифікат">
                            <ActionIcon
                              size="sm"
                              variant="subtle"
                              color="red"
                              loading={busyId === cert.id}
                              onClick={() => void handleCancelCert(cert)}
                            >
                              <IconX size={13} />
                            </ActionIcon>
                          </Tooltip>
                        ) : null}
                      </Group>
                    </div>
                  )
                })}
              </div>
            )}
          </Stack>
        )}
      </Stack>
    </Modal>
  )
}
