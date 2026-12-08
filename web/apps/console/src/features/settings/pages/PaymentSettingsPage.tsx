import { ActionIcon, Alert, Button, Checkbox, SegmentedControl, Select, Stack, Switch, TextInput, Tooltip } from '@mantine/core'
import { IconBrandApple, IconBuildingBank, IconClockHour4, IconCreditCard, IconCreditCardPay, IconDeviceFloppy, IconReceipt, IconRefresh, IconWallet } from '@tabler/icons-react'
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { formatDateTime } from '@polivalko/shared/lib/format'
import { usePermissions } from '@/features/auth'
import { useRegister, type MoneyAccountRow } from '@/shared/api/accounting'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { LeaveGuard } from '@/shared/ui/LeaveGuard'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { TableChip } from '@/shared/ui/TableChip'
import {
  FISCAL_REGISTERS_CHANGED_EVENT,
  checkPaymentGateway,
  getBankTransferSettings,
  getFiscalRegisters,
  getFiscalSettings,
  getPaymentGateways,
  getPaymentSettings,
  saveBankTransferSettings,
  saveFiscalSettings,
  savePaymentGateways,
  type BankTransferSettings,
  type FiscalGateway,
  type FiscalRegistersResponse,
  type PaymentGateways,
  type PaymentSettings,
  type ReceiptMoments,
} from '../api/settingsApi'
import {
  getPosTerminals,
  POS_TERMINALS_CHANGED_EVENT,
  type PosTerminalsResponse,
} from '@/shared/api/posTerminals'
import { FiscalRegistersSection } from '../components/FiscalRegistersSection'
import { PosTerminalsSection } from '../components/PosTerminalsSection'
import { SettingsCard, SettingsDirty, SettingsHero, SettingsSectionList, useSettingsSection, type SettingsSection } from '../components/SettingsSplit'
import { modeChip, PAYMENT_METHODS, providerLabel, receiptMomentLabel, receiptMomentTone } from '../lib/paymentLabels'
import './settings.css'

type PaymentSectionKey = 'mono' | 'liqpay' | 'wallets' | 'iban' | 'settlement' | 'card' | 'fiscal' | 'terminals' | 'moments'

const EDIT_KEYS: readonly PaymentSectionKey[] = ['mono', 'liqpay', 'wallets', 'iban', 'settlement', 'fiscal', 'terminals', 'moments']
const VIEW_KEYS: readonly PaymentSectionKey[] = ['card', 'fiscal', 'moments']

const FORM_ID = 'settings-payments-form'

const MOMENT_OPTIONS = [
  { value: 'payment', label: 'Одразу після оплати' },
  { value: 'completion', label: 'Коли замовлення виконане' },
  { value: 'none', label: 'Не видавати (чек дає каса магазину)' },
]

function momentsChanged(a: ReceiptMoments, b: ReceiptMoments): boolean {
  return a.card !== b.card || a.cashOnDelivery !== b.cashOnDelivery || a.pickup !== b.pickup || (a.bankTransfer ?? 'none') !== (b.bankTransfer ?? 'none')
}

function momentsSummary(value: ReceiptMoments): string {
  const automatic = [value.card, value.cashOnDelivery, value.pickup, value.bankTransfer ?? 'none'].filter((moment) => moment !== 'none').length
  return automatic ? `Автоматично: ${automatic} з 4` : 'Не видається'
}

export function PaymentSettingsPage() {
  const payments = useApiQuery('settings-payments', () => getPaymentSettings())
  const gateways = useApiQuery('settings-payment-gateways', () => getPaymentGateways())
  const fiscal = useApiQuery('settings-fiscal', () => getFiscalSettings())
  const fiscalRegisters = useApiQuery('settings-fiscal-registers', () => getFiscalRegisters())
  const posTerminals = useApiQuery('settings-pos-terminals', () => getPosTerminals())
  const bankTransfer = useApiQuery('settings-bank-transfer', () => getBankTransferSettings())
  const editable =
    gateways.status === 'ready' && gateways.data &&
    fiscal.status === 'ready' && fiscal.data &&
    fiscalRegisters.status === 'ready' && fiscalRegisters.data &&
    bankTransfer.status === 'ready' && bankTransfer.data
  const settled = payments.data && (gateways.status === 'ready' || gateways.status === 'forbidden' || gateways.status === 'error')

  const reloadRegisters = fiscalRegisters.reload
  const reloadTerminals = posTerminals.reload
  const reloadFiscal = fiscal.reload
  const reloadPayments = payments.reload
  useEffect(() => {
    const onChanged = () => {
      reloadRegisters()
      reloadFiscal()
      reloadPayments()
    }
    const onTerminalsChanged = () => reloadTerminals()
    window.addEventListener(FISCAL_REGISTERS_CHANGED_EVENT, onChanged)
    window.addEventListener(POS_TERMINALS_CHANGED_EVENT, onTerminalsChanged)
    return () => {
      window.removeEventListener(FISCAL_REGISTERS_CHANGED_EVENT, onChanged)
      window.removeEventListener(POS_TERMINALS_CHANGED_EVENT, onTerminalsChanged)
    }
  }, [reloadRegisters, reloadTerminals, reloadFiscal, reloadPayments])

  function reload() {
    payments.reload()
    gateways.reload()
    fiscal.reload()
    fiscalRegisters.reload()
    posTerminals.reload()
    bankTransfer.reload()
  }

  if (settled && editable) {
    return (
      <GatewaysForm
        value={payments.data!}
        initial={gateways.data!}
        fiscal={fiscal.data!}
        fiscalRegisters={fiscalRegisters.data!}
        posTerminals={posTerminals.data ?? { revision: null, terminals: [] }}
        bankTransfer={bankTransfer.data!}
        onBankTransferSaved={(saved) => {
          bankTransfer.setData(saved)
          payments.reload()
        }}
        onFiscalSaved={(saved) => {
          fiscal.setData(saved)
          payments.reload()
        }}
        onFiscalRegistersSaved={(saved) => {
          fiscalRegisters.setData(saved)
          fiscal.reload()
          payments.reload()
        }}
        onPosTerminalsSaved={(saved) => {
          posTerminals.setData(saved)
        }}
        onSaved={(saved) => {
          gateways.setData(saved)
          payments.reload()
        }}
        onReload={reload}
        busyReload={
          payments.isFetching ||
          gateways.isFetching ||
          fiscal.isFetching ||
          fiscalRegisters.isFetching ||
          posTerminals.isFetching ||
          bankTransfer.isFetching
        }
      />
    )
  }

  return (
    <ListPage className="settings-page">
      <PageHeader
        title="Оплата й чеки"
        actions={
          <Button variant="default" leftSection={<IconRefresh size={16} stroke={1.8} />} loading={payments.isFetching} onClick={reload}>
            Оновити
          </Button>
        }
      />
      {settled ? (
        <PaymentView value={payments.data!} />
      ) : payments.status === 'error' || payments.status === 'forbidden' ? (
        <PageState
          kind={payments.status}
          description={problemMessage(payments.problem, 'Спробуйте ще раз. Якщо помилка повториться, повідомте розробника.')}
          onRetry={payments.status === 'error' ? payments.reload : undefined}
        />
      ) : (
        <PageState kind="loading" />
      )}
    </ListPage>
  )
}

/** For staff without the right to change banks: what the shop accepts, without keys. */
function PaymentView({ value }: { value: PaymentSettings }) {
  const [active, select] = useSettingsSection(VIEW_KEYS)
  const paymentMode = modeChip(value.mode)
  const sections = [
    { key: 'card' as const, name: 'Оплата онлайн', hint: providerLabel(value.provider), icon: IconCreditCard, state: <TableChip dot tone={paymentMode.tone} value={paymentMode.label} /> },
    ...commonSections(value),
  ]
  const section = sections.find((item) => item.key === active) ?? sections[0]

  return (
    <ListPageBody>
      <div className="home-workspace settings-form">
        <SettingsSectionList
          label="Оплата й чеки"
          sections={sections}
          active={active}
          onSelect={select}
          top={<p className="settings-list-note">Банки й ключі змінює працівник із правом «Оплата й каса: банки, Checkbox, ключі».</p>}
        />
        <section key={active} className="app-split-detail" aria-label={section.name}>
          {active === 'card' ? (
            <>
              <SettingsHero section={section} kicker="Оплата й чеки" />
              <SettingsCard title="Стан">
                <dl className="app-split-fields">
                  <div>
                    <dt>Банки</dt>
                    <dd>{providerLabel(value.provider)}</dd>
                  </div>
                  <div>
                    <dt>Режим</dt>
                    <dd>
                      <TableChip dot tone={paymentMode.tone} value={paymentMode.label} />
                    </dd>
                  </div>
                  <ReconcileField value={value} />
                </dl>
              </SettingsCard>
            </>
          ) : (
            <CommonDetail active={active} section={section} value={value} />
          )}
        </section>
      </div>
    </ListPageBody>
  )
}

function GatewaysForm({
  value,
  initial,
  fiscal,
  fiscalRegisters,
  posTerminals,
  bankTransfer,
  onSaved,
  onFiscalSaved,
  onFiscalRegistersSaved,
  onPosTerminalsSaved,
  onBankTransferSaved,
  onReload,
  busyReload,
}: {
  value: PaymentSettings
  initial: PaymentGateways
  fiscal: FiscalGateway
  fiscalRegisters: FiscalRegistersResponse
  posTerminals: PosTerminalsResponse
  bankTransfer: BankTransferSettings
  onSaved: (value: PaymentGateways) => void
  onFiscalSaved: (value: FiscalGateway) => void
  onFiscalRegistersSaved: (value: FiscalRegistersResponse) => void
  onPosTerminalsSaved: (value: PosTerminalsResponse) => void
  onBankTransferSaved: (value: BankTransferSettings) => void
  onReload: () => void
  busyReload: boolean
}) {
  const { can } = usePermissions()
  const [active, select] = useSettingsSection(EDIT_KEYS)
  const bankAccounts = useRegister<MoneyAccountRow[]>('accounts?kind=bank', can(PermissionKeys.Accounting.View))
  const [monoEnabled, setMonoEnabled] = useState(initial.mono.enabled)
  const [monoToken, setMonoToken] = useState('')
  const [clearMono, setClearMono] = useState(false)
  const [liqPayEnabled, setLiqPayEnabled] = useState(initial.liqPay.enabled)
  const [publicKey, setPublicKey] = useState('')
  const [privateKey, setPrivateKey] = useState('')
  const [clearLiqPay, setClearLiqPay] = useState(false)
  const [walletsEnabled, setWalletsEnabled] = useState(initial.wallets.enabled)
  const [walletsProvider, setWalletsProvider] = useState(initial.wallets.provider || 'mono')
  const [settlementAccountId, setSettlementAccountId] = useState<string | null>(initial.settlementAccountId ?? null)
  const [ibanEnabled, setIbanEnabled] = useState(bankTransfer.enabled)
  const [ibanRecipient, setIbanRecipient] = useState(bankTransfer.recipientName ?? '')
  const [ibanTaxId, setIbanTaxId] = useState(bankTransfer.taxId ?? '')
  const [ibanCode, setIbanCode] = useState(bankTransfer.iban ?? '')
  const [ibanError, setIbanError] = useState<string>()
  const [ibanBank, setIbanBank] = useState(bankTransfer.bankName ?? '')
  const [ibanPurpose, setIbanPurpose] = useState(bankTransfer.purposeTemplate ?? 'Оплата замовлення №{number}')
  const [moments, setMoments] = useState<ReceiptMoments>(fiscal.issueOn)
  const [busy, setBusy] = useState<'check-mono' | 'check-liqpay' | 'save' | null>(null)
  const [message, setMessage] = useState<{ error: boolean; text: string } | null>(null)
  const guard = useRef(false)

  const monoHasKey = initial.mono.hasToken && !clearMono
  const liqPayHasKeys = !!initial.liqPay.publicKey && initial.liqPay.hasPrivateKey && !clearLiqPay
  const walletBankOn = walletsProvider === 'liqpay' ? liqPayEnabled : monoEnabled
  const banksDirty =
    monoEnabled !== initial.mono.enabled || !!monoToken || clearMono || liqPayEnabled !== initial.liqPay.enabled || !!publicKey || !!privateKey || clearLiqPay
    || walletsEnabled !== initial.wallets.enabled || walletsProvider !== (initial.wallets.provider || 'mono')
    || (settlementAccountId ?? null) !== (initial.settlementAccountId ?? null)
  const ibanDirty =
    ibanEnabled !== bankTransfer.enabled
    || ibanRecipient !== (bankTransfer.recipientName ?? '')
    || ibanTaxId !== (bankTransfer.taxId ?? '')
    || ibanCode !== (bankTransfer.iban ?? '')
    || ibanBank !== (bankTransfer.bankName ?? '')
    || ibanPurpose !== (bankTransfer.purposeTemplate ?? 'Оплата замовлення №{number}')
  const cashDirty = momentsChanged(moments, fiscal.issueOn)

  async function saveIban(): Promise<string | null> {
    const result = await withCsrf((headers) =>
      saveBankTransferSettings(headers, {
        enabled: ibanEnabled,
        recipientName: ibanRecipient.trim() || null,
        taxId: ibanTaxId.trim() || null,
        iban: ibanCode.trim() || null,
        bankName: ibanBank.trim() || null,
        purposeTemplate: ibanPurpose.trim() || null,
      }),
    )
    if (!result.data) {
      const errors = fieldErrors(result.error)
      setIbanError(errors.iban)
      return Object.values(errors).join(' ') || problemMessage(result.error, 'Реквізити IBAN не збережено.')
    }
    setIbanError(undefined)
    onBankTransferSaved(result.data)
    setIbanRecipient(result.data.recipientName ?? '')
    setIbanTaxId(result.data.taxId ?? '')
    setIbanCode(result.data.iban ?? '')
    setIbanBank(result.data.bankName ?? '')
    setIbanPurpose(result.data.purposeTemplate ?? 'Оплата замовлення №{number}')
    return null
  }

  async function saveCash(): Promise<string | null> {
    const result = await withCsrf((headers) =>
      saveFiscalSettings(headers, {
        revision: fiscal.revision ?? null,
        enabled: fiscal.enabled,
        licenseKey: null,
        cashierLogin: null,
        cashierPassword: null,
        clearKeys: false,
        issueOn: { ...moments, bankTransfer: moments.bankTransfer ?? 'none' },
      }),
    )
    if (!result.data) return Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Налаштування чеків не збережено.')
    onFiscalSaved(result.data)
    setMoments(result.data.issueOn)
    return null
  }

  async function run(action: 'check-mono' | 'check-liqpay' | 'save') {
    if (guard.current) return
    guard.current = true
    setBusy(action)
    setMessage(null)
    try {
      if (action === 'save' && !banksDirty) {
        if (!cashDirty && !ibanDirty) {
          setMessage({ error: false, text: 'Змін немає.' })
          return
        }
        const errs: string[] = []
        if (ibanDirty) {
          const e = await saveIban()
          if (e) errs.push(e)
        }
        if (cashDirty) {
          const e = await saveCash()
          if (e) errs.push(e)
        }
        setMessage(errs.length ? { error: true, text: errs.join(' ') } : { error: false, text: 'Налаштування збережено.' })
        return
      }

      if (action !== 'save') {
        const provider = action === 'check-mono' ? 'mono' : 'liqpay'
        const result = await withCsrf((headers) =>
          checkPaymentGateway(headers, {
            provider,
            monoToken: provider === 'mono' ? monoToken || null : null,
            liqPayPublicKey: provider === 'liqpay' ? publicKey || null : null,
            liqPayPrivateKey: provider === 'liqpay' ? privateKey || null : null,
          }),
        )
        setMessage(
          result.data
            ? { error: false, text: `${result.data.message} Щоб покупці бачили цей банк, увімкніть його й збережіть.` }
            : { error: true, text: Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Не вдалося перевірити ключі.') },
        )
        return
      }

      const result = await withCsrf((headers) =>
        savePaymentGateways(headers, {
          revision: initial.revision ?? null,
          monoEnabled,
          monoToken: monoToken || null,
          clearMonoToken: clearMono,
          liqPayEnabled,
          liqPayPublicKey: publicKey || null,
          liqPayPrivateKey: privateKey || null,
          clearLiqPayKeys: clearLiqPay,
          walletsEnabled,
          walletsProvider,
          settlementAccountId,
        }),
      )
      if (!result.data) {
        setMessage({ error: true, text: Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Налаштування не збережено.') })
        return
      }
      onSaved(result.data)
      setMonoToken('')
      setPublicKey('')
      setPrivateKey('')
      setClearMono(false)
      setClearLiqPay(false)
      const names = result.data.options.map((option) => option.name).join(', ')
      const banks = names ? `Збережено. Покупець бачить: ${names}.` : 'Збережено. Онлайн-оплату вимкнено.'
      const extraErrors: string[] = []
      if (ibanDirty) {
        const e = await saveIban()
        if (e) extraErrors.push(`IBAN: ${e}`)
      }
      if (cashDirty) {
        const e = await saveCash()
        if (e) extraErrors.push(`Каса: ${e}`)
      }
      setMessage(extraErrors.length ? { error: true, text: `${banks} Але ${extraErrors.join(' ')}` } : { error: false, text: banks })
    } catch {
      setMessage({ error: true, text: 'Сервер не відповідає. Перевірте з’єднання й повторіть спробу.' })
    } finally {
      guard.current = false
      setBusy(null)
    }
  }

  function submit(event: FormEvent) {
    event.preventDefault()
    void run('save')
  }

  const offered = initial.options.map((option) => option.name).join(', ')
  const sections: SettingsSection<PaymentSectionKey>[] = [
    { key: 'mono', name: 'monobank', hint: 'Plata by mono: картка будь-якого банку', icon: IconCreditCard, state: bankChip(monoEnabled, monoHasKey, !!monoToken) },
    { key: 'liqpay', name: 'ПриватБанк', hint: 'LiqPay: картка, Приват24', icon: IconBuildingBank, state: bankChip(liqPayEnabled, liqPayHasKeys, !!(publicKey || privateKey)) },
    {
      key: 'wallets',
      name: 'Apple Pay і Google Pay',
      hint: walletsProvider === 'liqpay' ? 'Через ПриватБанк (LiqPay)' : 'Через monobank',
      icon: IconBrandApple,
      state: walletsEnabled ? (
        walletBankOn ? <TableChip dot tone="success" value="Увімкнено" /> : <TableChip dot tone="warning" value="Банк вимкнено" />
      ) : (
        <TableChip dot tone="neutral" value="Вимкнено" />
      ),
    },
    {
      key: 'iban',
      name: 'За реквізитами (IBAN)',
      hint: ibanCode ? ibanCode : 'Прямий переказ на розрахунковий рахунок',
      icon: IconBuildingBank,
      state: ibanDirty ? (
        <TableChip dot tone="warning" value="Не збережено" />
      ) : ibanEnabled ? (
        <TableChip dot tone="success" value="Увімкнено" />
      ) : (
        <TableChip dot tone="neutral" value="Вимкнено" />
      ),
    },
    {
      key: 'settlement',
      name: 'Зарахування в облік',
      hint: 'Автопроводка онлайн-оплат у «Каси й рахунки»',
      icon: IconWallet,
      state: settlementAccountId ? (
        <TableChip dot tone="success" value="Підключено" />
      ) : (
        <TableChip dot tone="neutral" value="Не обрано" />
      ),
    },
    {
      key: 'fiscal',
      name: 'Каси Checkbox (ПРРО)',
      hint: (() => {
        const enabledRegs = fiscalRegisters.registers.filter((r) => r.enabled)
        return enabledRegs.length > 0
          ? `Підключено: ${enabledRegs.map((r) => r.label).join(', ')}`
          : 'Фіскальні чеки через програмні каси ФОПів'
      })(),
      icon: IconReceipt,
      state: (() => {
        const enabledRegs = fiscalRegisters.registers.filter((r) => r.enabled)
        const total = fiscalRegisters.registers.length
        if (enabledRegs.length > 0) {
          return <TableChip dot tone="success" value={`Увімкнено: ${enabledRegs.length}${total > enabledRegs.length ? ` з ${total}` : ''}`} />
        }
        if (fiscal.provider === 'Stub') {
          return <TableChip dot tone="warning" value="Тестова заглушка" />
        }
        return <TableChip dot tone="neutral" value={total > 0 ? `Налаштовано: 0 з ${total}` : 'Не підключено'} />
      })(),
    },
    {
      key: 'terminals',
      name: 'POS-термінали (Конфігуратор)',
      hint: (() => {
        const enabledTerms = posTerminals.terminals.filter((t) => t.enabled)
        return enabledTerms.length > 0
          ? `Підключено: ${enabledTerms.map((t) => t.label).join(', ')}`
          : 'Передача суми на банківські термінали (Castles / PayLink / ПриватБанк)'
      })(),
      icon: IconCreditCardPay,
      state: (() => {
        const enabledCount = posTerminals.terminals.filter((t) => t.enabled).length
        const total = posTerminals.terminals.length
        if (enabledCount > 0) {
          return <TableChip dot tone="success" value={`Увімкнено: ${enabledCount}${total > enabledCount ? ` з ${total}` : ''}`} />
        }
        return <TableChip dot tone="neutral" value={total > 0 ? `Налаштовано: 0 з ${total}` : 'Не підключено'} />
      })(),
    },
    {
      key: 'moments',
      name: 'Коли видається чек',
      hint: 'Для кожного способу оплати',
      icon: IconClockHour4,
      state: <TableChip dot tone={momentsChanged(moments, fiscal.issueOn) ? 'warning' : 'neutral'} value={momentsChanged(moments, fiscal.issueOn) ? 'Не збережено' : momentsSummary(moments)} />,
    },
  ]
  const section = sections.find((item) => item.key === active) ?? sections[0]

  const isDirty = banksDirty || ibanDirty || cashDirty

  return (
    <ListPage className="settings-page">
      <LeaveGuard when={isDirty} />
      <PageHeader
        title="Оплата й чеки"
        actions={
          <>
            <SettingsDirty dirty={isDirty} />
            <Tooltip label="Оновити" openDelay={350} position="bottom">
              <ActionIcon variant="default" radius="xl" aria-label="Оновити" loading={busyReload} disabled={!!busy} onClick={onReload}>
                <IconRefresh size={16} stroke={1.8} />
              </ActionIcon>
            </Tooltip>
            <Button type="submit" form={FORM_ID} loading={busy === 'save'} disabled={!!busy} leftSection={<IconDeviceFloppy size={16} stroke={1.8} />}>
              Зберегти
            </Button>
          </>
        }
      />
      <ListPageBody>
        <form id={FORM_ID} className="home-workspace settings-form" onSubmit={submit} aria-label="Налаштування оплати">
          <SettingsSectionList
            label="Оплата й чеки"
            sections={sections}
            active={active}
            onSelect={select}
            top={
              <>
                {message ? (
                  <Alert color={message.error ? 'red' : 'green'} role={message.error ? 'alert' : 'status'}>
                    {message.text}
                  </Alert>
                ) : null}
                <p className="settings-list-note">
                  {offered ? `Покупець зараз бачить: ${offered}.` : 'Онлайн-оплата на сайті вимкнена.'}
                  {initial.source === 'environment' ? ' Зараз діють налаштування сервера; після першого збереження діятимуть ці.' : ''}
                </p>
              </>
            }
          />

          <section key={active} className="app-split-detail" aria-label={section.name}>
            {active === 'mono' ? (
              <>
                <SettingsHero
                  section={section}
                  kicker="Оплата онлайн"
                />
                <SettingsCard title="Підключення">
                  <Stack gap="md">
                    <Switch label="Приймати оплату через monobank" checked={monoEnabled} disabled={!!busy || clearMono} onChange={(e) => setMonoEnabled(e.currentTarget.checked)} />
                    <TextInput
                      label="Токен (X-Token)"
                      type="password"
                      autoComplete="new-password"
                      value={monoToken}
                      disabled={!!busy || clearMono}
                      placeholder={monoHasKey ? 'Новий токен для заміни збереженого' : 'Вставте токен monobank'}
                      description={monoHasKey ? 'Токен збережено. Залиште поле порожнім, щоб використати його.' : 'Зберігається зашифрованим і не показується після збереження.'}
                      onChange={(e) => setMonoToken(e.currentTarget.value.trim())}
                    />
                    <div>
                      <Button variant="default" loading={busy === 'check-mono'} disabled={!!busy || clearMono || (!monoToken && !monoHasKey)} onClick={() => void run('check-mono')}>
                        Перевірити токен
                      </Button>
                    </div>
                    <Verified at={initial.mono.verifiedAt} />
                    {initial.mono.hasToken ? (
                      <Checkbox
                        label="Видалити збережений токен"
                        checked={clearMono}
                        disabled={!!busy}
                        onChange={(e) => {
                          const checked = e.currentTarget.checked
                          setClearMono(checked)
                          if (checked) {
                            setMonoEnabled(false)
                            setMonoToken('')
                          }
                        }}
                      />
                    ) : null}
                  </Stack>
                </SettingsCard>
                <SettingsCard title="Звірка">
                  <dl className="app-split-fields">
                    <ReconcileField value={value} />
                  </dl>
                  <p className="settings-note">
                    Звірка у фоні перевіряє статуси оплат у банку. Її стан і запуск — у розділі «Система → Інтеграції».
                  </p>
                </SettingsCard>
              </>
            ) : null}

            {active === 'liqpay' ? (
              <>
                <SettingsHero
                  section={section}
                  kicker="Оплата онлайн"
                />
                <SettingsCard title="Підключення">
                  <Stack gap="md">
                    <Switch
                      label="Приймати оплату через ПриватБанк (LiqPay)"
                      checked={liqPayEnabled}
                      disabled={!!busy || clearLiqPay}
                      onChange={(e) => setLiqPayEnabled(e.currentTarget.checked)}
                    />
                    <TextInput
                      label="Публічний ключ (public_key)"
                      autoComplete="off"
                      value={publicKey}
                      disabled={!!busy || clearLiqPay}
                      placeholder={initial.liqPay.publicKey && !clearLiqPay ? initial.liqPay.publicKey : 'i00000000000'}
                      description={initial.liqPay.publicKey && !clearLiqPay ? 'Залиште порожнім, щоб лишити збережений.' : undefined}
                      onChange={(e) => setPublicKey(e.currentTarget.value.trim())}
                    />
                    <TextInput
                      label="Приватний ключ (private_key)"
                      type="password"
                      autoComplete="new-password"
                      value={privateKey}
                      disabled={!!busy || clearLiqPay}
                      placeholder={initial.liqPay.hasPrivateKey && !clearLiqPay ? 'Новий ключ для заміни збереженого' : 'Вставте приватний ключ'}
                      description="Зберігається зашифрованим і не показується після збереження."
                      onChange={(e) => setPrivateKey(e.currentTarget.value.trim())}
                    />
                    <div>
                      <Button
                        variant="default"
                        loading={busy === 'check-liqpay'}
                        disabled={!!busy || clearLiqPay || (!(publicKey || initial.liqPay.publicKey) || !(privateKey || initial.liqPay.hasPrivateKey))}
                        onClick={() => void run('check-liqpay')}
                      >
                        Перевірити ключі
                      </Button>
                    </div>
                    <Verified at={initial.liqPay.verifiedAt} />
                    {initial.liqPay.publicKey || initial.liqPay.hasPrivateKey ? (
                      <Checkbox
                        label="Видалити збережені ключі"
                        checked={clearLiqPay}
                        disabled={!!busy}
                        onChange={(e) => {
                          const checked = e.currentTarget.checked
                          setClearLiqPay(checked)
                          if (checked) {
                            setLiqPayEnabled(false)
                            setPublicKey('')
                            setPrivateKey('')
                          }
                        }}
                      />
                    ) : null}
                  </Stack>
                </SettingsCard>
              </>
            ) : null}

            {active === 'wallets' ? (
              <>
                <SettingsHero
                  section={section}
                  kicker="Оплата онлайн"
                />
                <SettingsCard title="Швидка оплата з телефона">
                  <Stack gap="md">
                    <Switch label="Показувати Apple Pay / Google Pay окремим способом" checked={walletsEnabled} disabled={!!busy} onChange={(e) => setWalletsEnabled(e.currentTarget.checked)} />
                    <div>
                      <p className="settings-muted">Через який банк</p>
                      <SegmentedControl
                        value={walletsProvider}
                        disabled={!!busy}
                        onChange={setWalletsProvider}
                        data={[
                          { value: 'mono', label: 'monobank' },
                          { value: 'liqpay', label: 'ПриватБанк' },
                        ]}
                      />
                    </div>
                    {walletsEnabled && !walletBankOn ? <Alert color="yellow">Увімкніть цей банк у його розділі, інакше пункт не з’явиться в магазині.</Alert> : null}
                    <p className="settings-note">
                      Apple Pay і Google Pay мають бути ввімкнені в кабінеті банку. Перевірте на телефоні тестовою оплатою після збереження.
                    </p>
                  </Stack>
                </SettingsCard>
              </>
            ) : null}

            {active === 'iban' ? (
              <>
                <SettingsHero section={section} kicker="Безготівкова оплата" />
                <SettingsCard title="Реквізити для покупця">
                  <Stack gap="md">
                    <Switch
                      label="Показувати «За реквізитами (IBAN)» при оформленні замовлення"
                      checked={ibanEnabled}
                      disabled={!!busy}
                      onChange={(e) => setIbanEnabled(e.currentTarget.checked)}
                    />
                    <TextInput
                      label="Отримувач (ФОП або ТОВ)"
                      placeholder="ФОП Мельниченко Олександр…"
                      required={ibanEnabled}
                      maxLength={200}
                      disabled={!!busy}
                      value={ibanRecipient}
                      onChange={(e) => setIbanRecipient(e.currentTarget.value)}
                    />
                    <TextInput
                      label="ЄДРПОУ / ІПН"
                      maxLength={30}
                      disabled={!!busy}
                      value={ibanTaxId}
                      onChange={(e) => setIbanTaxId(e.currentTarget.value)}
                    />
                    <TextInput
                      label="Рахунок IBAN"
                      error={ibanError}
                      placeholder="UA000000000000000000000000000"
                      required={ibanEnabled}
                      maxLength={40}
                      disabled={!!busy}
                      value={ibanCode}
                      onChange={(e) => { setIbanCode(e.currentTarget.value); setIbanError(undefined) }}
                    />
                    <TextInput
                      label="Назва банку (необов’язково)"
                      placeholder="АТ КБ «ПриватБанк» / АТ «Універсал Банк»"
                      maxLength={200}
                      disabled={!!busy}
                      value={ibanBank}
                      onChange={(e) => setIbanBank(e.currentTarget.value)}
                    />
                    <TextInput
                      label="Шаблон призначення платежу"
                      description="Плейсхолдер {number} автоматично замінюється на номер замовлення."
                      maxLength={200}
                      disabled={!!busy}
                      value={ibanPurpose}
                      onChange={(e) => setIbanPurpose(e.currentTarget.value)}
                    />
                  </Stack>
                </SettingsCard>
              </>
            ) : null}

            {active === 'settlement' ? (
              <>
                <SettingsHero section={section} kicker="Фінансовий облік" />
                <SettingsCard title="Рахунок для онлайн-оплат">
                  <Stack gap="md">
                    <Select
                      label="Банківський рахунок для автозарахування"
                      description="Підтверджені онлайн-оплати (monobank / LiqPay) і повернення автоматично створюватимуть проводку в розділі «Каси й рахунки»."
                      placeholder="Не зараховувати автоматично"
                      clearable
                      searchable
                      filter={smartOptionsFilter}
                      disabled={!!busy}
                      value={settlementAccountId}
                      onChange={setSettlementAccountId}
                      data={(bankAccounts.data ?? [])
                        .filter((a) => !a.isArchived && a.kind === 'bank')
                        .map((a) => ({ value: a.id, label: `${a.title} (${a.organization})` }))}
                    />
                    {(bankAccounts.data ?? []).filter((a) => !a.isArchived && a.kind === 'bank').length === 0 && (
                      <p className="settings-note">
                        Щоб увімкнути автозарахування, спершу створіть банківський рахунок у розділі «Розрахунки → Каси й рахунки».
                      </p>
                    )}
                  </Stack>
                </SettingsCard>
              </>
            ) : null}

            {active === 'fiscal' ? (
              <>
                <SettingsHero
                  section={section}
                  kicker="Чеки · ПРРО"
                />
                <FiscalRegistersSection
                  data={fiscalRegisters}
                  stubAvailable={fiscal.stubAvailable}
                  onSaved={onFiscalRegistersSaved}
                />
              </>
            ) : null}

            {active === 'terminals' ? (
              <>
                <SettingsHero
                  section={section}
                  kicker="Обладнання · Каса"
                />
                <PosTerminalsSection
                  data={posTerminals}
                  onSaved={onPosTerminalsSaved}
                />
              </>
            ) : null}

            {active === 'moments' ? (
              <>
                <SettingsHero section={section} kicker="Чеки" />
                <SettingsCard title="Способи оплати">
                  <Stack gap="md">
                    {PAYMENT_METHODS.map((method) => (
                      <Select
                        key={method.key}
                        label={method.label}
                        description={method.hint}
                        allowDeselect={false}
                        disabled={!!busy}
                        value={moments[method.key] ?? 'none'}
                        data={method.key === 'card' || method.key === 'bankTransfer' ? MOMENT_OPTIONS : MOMENT_OPTIONS.filter((option) => option.value !== 'payment')}
                        onChange={(next) => next && setMoments((current) => ({ ...current, [method.key]: next }))}
                      />
                    ))}
                    {fiscal.provider === 'Disabled' && !fiscal.enabled ? <Alert color="yellow">E-commerce каса вимкнена, тож сайт зараз не видає чеки автоматично.</Alert> : null}
                  </Stack>
                </SettingsCard>
              </>
            ) : null}
          </section>
        </form>
      </ListPageBody>
    </ListPage>
  )
}

function bankChip(enabled: boolean, hasKey: boolean, typed: boolean): ReactNode {
  if (typed) return <TableChip dot tone="warning" value="Не збережено" />
  if (enabled && hasKey) return <TableChip dot tone="success" value="Увімкнено" />
  if (enabled) return <TableChip dot tone="warning" value="Немає ключа" />
  return <TableChip dot tone="neutral" value={hasKey ? 'Вимкнено' : 'Не підключено'} />
}

function Verified({ at }: { at: string | null }) {
  return <p className="settings-muted">{at ? `Банк прийняв ключі ${formatDateTime(at)}.` : 'Ключі перевіряються в банку під час збереження.'}</p>
}

function ReconcileField({ value }: { value: PaymentSettings }) {
  return (
    <div>
      <dt>Остання звірка оплат</dt>
      <dd>{value.lastReconcileAt ? formatDateTime(value.lastReconcileAt) : <span className="app-split-value-empty">ще не було</span>}</dd>
    </div>
  )
}

function commonSections(value: PaymentSettings): SettingsSection<PaymentSectionKey>[] {
  const fiscalMode = modeChip(value.fiscalMode)
  const automatic = PAYMENT_METHODS.filter((method) => receiptMomentTone(value.issueOn?.[method.key]) === 'success').length
  return [
    { key: 'fiscal', name: 'Фіскальні чеки', hint: providerLabel(value.fiscalProvider), icon: IconReceipt, state: <TableChip dot tone={fiscalMode.tone} value={fiscalMode.label} /> },
    {
      key: 'moments',
      name: 'Коли видається чек',
      hint: 'Для кожного способу оплати',
      icon: IconClockHour4,
      state: automatic ? <TableChip dot tone="success" value={`Автоматично: ${automatic} з ${PAYMENT_METHODS.length}`} /> : <TableChip dot tone="neutral" value="Не видається" />,
    },
  ]
}

function CommonDetail({ active, section, value }: { active: PaymentSectionKey; section: SettingsSection<PaymentSectionKey>; value: PaymentSettings }) {
  const fiscalMode = modeChip(value.fiscalMode)
  if (active === 'fiscal') {
    return (
      <>
        <SettingsHero section={section} kicker="Оплата й чеки" />
        <SettingsCard title="Стан">
          <dl className="app-split-fields">
            <div>
              <dt>Каса</dt>
              <dd>{providerLabel(value.fiscalProvider)}</dd>
            </div>
            <div>
              <dt>Режим</dt>
              <dd>
                <TableChip dot tone={fiscalMode.tone} value={fiscalMode.label} />
              </dd>
            </div>
          </dl>
          <p className="settings-note">
            {value.fiscalProvider.toLowerCase() === 'disabled' ? 'Каса вимкнена, тому сайт не видає чеки автоматично.' : 'Чеки й повернення по замовленню видно в картці замовлення.'}
          </p>
        </SettingsCard>
      </>
    )
  }

  return (
    <>
      <SettingsHero section={section} kicker="Оплата й чеки" />
      <SettingsCard title="Способи оплати">
        <ul className="settings-moments">
          {PAYMENT_METHODS.map((method) => (
            <li key={method.key}>
              <span className="settings-moment-method">
                <span>{method.label}</span>
                <span className="settings-muted">{method.hint}</span>
              </span>
              <TableChip tone={receiptMomentTone(value.issueOn?.[method.key])} value={receiptMomentLabel(value.issueOn?.[method.key])} />
            </li>
          ))}
        </ul>
      </SettingsCard>
    </>
  )
}
