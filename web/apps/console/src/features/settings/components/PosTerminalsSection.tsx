import {
  Alert,
  Button,
  Code,
  Group,
  Modal,
  NumberInput,
  PasswordInput,
  Select,
  Stack,
  Switch,
  Text,
  TextInput,
} from '@mantine/core'
import {
  IconCheck,
  IconDownload,
  IconHelpCircle,
  IconPlus,
  IconRadar,
  IconRefresh,
  IconSettings,
  IconTrash,
  IconWifi,
} from '@tabler/icons-react'
import { useEffect, useState, type FormEvent } from 'react'
import { usePermissions } from '@/features/auth'
import { useRegister } from '@/shared/api/accounting'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  deletePosTerminal,
  notifyPosTerminalsChanged,
  savePosTerminal,
  type PosTerminal,
  type PosTerminalDriver,
  type PosTerminalsResponse,
  type PosTerminalTransport,
} from '@/shared/api/posTerminals'
import {
  checkBridgeHealth,
  DEFAULT_BRIDGE_URL,
  defaultPortForDriver,
  discoverTerminalDevices,
  driverLabel,
  getBridgeToken,
  pingTerminal,
  setBridgeToken,
  type BridgeHealth,
  type DiscoveredTerminalDevice,
} from '@/shared/lib/terminalClient'
import { SettingsCard } from './SettingsSplit'

type OrgRef = { id: string; title: string }

const DRIVER_OPTIONS: { value: PosTerminalDriver; label: string }[] = [
  { value: 'paylink', label: 'PayLink (Castles / Android / Desktop, порт 9020)' },
  { value: 'privatbank_json', label: 'ПриватБанк JSON (TCP, порт 2000)' },
  { value: 'custom_http', label: 'Універсальний HTTP/JSON міст' },
]

const TRANSPORT_OPTIONS: { value: PosTerminalTransport; label: string }[] = [
  { value: 'local_bridge', label: 'Локальний міст на ПК касира (рекомендовано для HTTPS)' },
  { value: 'direct_http', label: 'Прямо з браузера (127.0.0.1 / локальний HTTP)' },
]

function shortFopLabel(title: string): string {
  const cleaned = title.replace(/^ФОП\s+/i, '').trim()
  const parts = cleaned.split(/\s+/)
  if (parts.length >= 2) return `${parts[0]} ${parts[1]}`
  return cleaned || title
}

export function PosTerminalsSection({
  data,
  onSaved,
}: {
  data: PosTerminalsResponse
  onSaved: (next: PosTerminalsResponse) => void
}) {
  const { can } = usePermissions()
  const refs = useRegister<{ organizations: OrgRef[] }>('references', can(PermissionKeys.Accounting.View))
  const organizations = [...(refs.data?.organizations ?? [])].sort((a, b) => a.title.localeCompare(b.title, 'uk'))
  const [editing, setEditing] = useState<{ mode: 'edit'; terminal: PosTerminal } | { mode: 'new'; presetOrg?: OrgRef } | null>(null)
  const [bridge, setBridge] = useState<BridgeHealth | null>(null)
  const [bridgeTokenInput, setBridgeTokenInput] = useState(() => getBridgeToken())
  const [checkingBridge, setCheckingBridge] = useState(false)
  const [guideOpen, setGuideOpen] = useState(false)
  const [pingingId, setPingingId] = useState<string | null>(null)
  const [pingStatusById, setPingStatusById] = useState<Record<string, { ok: boolean; text: string }>>({})

  const terminals = data.terminals
  const connectedOrgIds = new Set(terminals.map((t) => t.orgId).filter((id): id is string => !!id))
  const missingOrgs = organizations.filter((o) => !connectedOrgIds.has(o.id))

  async function refreshBridge() {
    setCheckingBridge(true)
    try {
      setBridge(await checkBridgeHealth())
    } finally {
      setCheckingBridge(false)
    }
  }

  useEffect(() => {
    let active = true
    void checkBridgeHealth().then((status) => {
      if (active) setBridge(status)
    })
    return () => {
      active = false
    }
  }, [])

  async function handleQuickPing(terminal: PosTerminal) {
    setPingingId(terminal.id)
    try {
      const res = await pingTerminal(terminal)
      setPingStatusById((prev) => ({ ...prev, [terminal.id]: { ok: res.ok, text: res.message } }))
      if (res.ok) notifySuccess(res.message)
      else notifyError(res.message)
    } catch (err) {
      const text = err instanceof Error ? err.message : 'Термінал не відповідає.'
      setPingStatusById((prev) => ({ ...prev, [terminal.id]: { ok: false, text } }))
      notifyError(text)
    } finally {
      setPingingId(null)
    }
  }

  async function handleSaveBridgeToken() {
    setBridgeToken(bridgeTokenInput)
    const status = await checkBridgeHealth()
    setBridge(status)
    if (status.online && status.authenticated !== false) {
      notifySuccess('Токен локального моста збережено та перевірено.')
    } else if (status.online) {
      notifyError('Міст онлайн, але токен спарювання не підійшов. Скопіюйте точний токен із файлу bridge-token.')
    } else {
      notifySuccess('Токен збережено для цього браузера. Запустіть локальний міст і натисніть «Перевірити».')
    }
  }

  return (
    <>
      <SettingsCard
        title="Банківські термінали"
        actions={
          <Button
            size="xs"
            radius="xl"
            leftSection={<IconPlus size={14} />}
            onClick={() => setEditing({ mode: 'new' })}
          >
            Додати термінал
          </Button>
        }
      >
        <Stack gap="md">
          <div className="fiscal-register-card" data-active={Boolean(bridge?.online && bridge?.authenticated !== false)}>
            <div className="fiscal-register-main">
              <div className="fiscal-register-title-row">
                <span className="fiscal-register-title">Локальний міст на ПК касира</span>
                <TableChip
                  dot
                  tone={bridge?.online ? (bridge.authenticated === false ? 'warning' : 'success') : 'warning'}
                  value={
                    checkingBridge
                      ? 'Перевірка…'
                      : bridge?.online
                        ? bridge.authenticated === false
                          ? 'Потрібен токен спарювання'
                          : `Підключено (${DEFAULT_BRIDGE_URL.replace('http://', '')})`
                        : 'Не запущений на цьому ПК'
                  }
                />
              </div>
              <div className="fiscal-register-meta">
                <div>
                  Потрібен, щоб HTTPS-консоль передавала суму напряму на банківські термінали у локальній мережі магазину (<Code>192.168.31.x</Code>).
                </div>
                <Group gap="xs" mt={6} align="flex-end" wrap="wrap">
                  <PasswordInput
                    size="xs"
                    w={320}
                    label="Токен локального моста (для цього ПК)"
                    placeholder="Вставте 64-символьний токен із файлу bridge-token"
                    value={bridgeTokenInput}
                    onChange={(e) => setBridgeTokenInput(e.currentTarget.value)}
                  />
                  <Button size="xs" variant="light" onClick={() => void handleSaveBridgeToken()}>
                    Зберегти токен
                  </Button>
                </Group>
              </div>
            </div>
            <div className="fiscal-register-actions">
              <Group gap={6} wrap="nowrap">
                <Button
                  component="a"
                  href="/downloads/polivalko-terminal-bridge.zip"
                  download="polivalko-terminal-bridge.zip"
                  size="xs"
                  variant="light"
                  color="teal"
                  leftSection={<IconDownload size={14} />}
                >
                  Завантажити міст (.zip)
                </Button>
                <Button
                  size="xs"
                  variant="subtle"
                  color="gray"
                  leftSection={<IconHelpCircle size={14} />}
                  onClick={() => setGuideOpen((v) => !v)}
                >
                  Інструкція
                </Button>
                <Button
                  size="xs"
                  variant="default"
                  leftSection={<IconRefresh size={14} />}
                  loading={checkingBridge}
                  onClick={() => void refreshBridge()}
                >
                  Перевірити
                </Button>
              </Group>
            </div>
          </div>

          {guideOpen ? (
            <Alert color="gray" variant="light">
              <Stack gap={6}>
                <Text size="xs" fw={600}>
                  Встановлення локального моста на ПК касира (Windows / macOS):
                </Text>
                <Text size="xs">
                  1. Натисніть <b>«Завантажити міст (.zip)»</b> і розпакуйте архів у теку (наприклад, <Code>C:\polivalko-bridge</Code>).
                </Text>
                <Text size="xs">
                  2. Для запуску двічі натисніть <Code>start-bridge.bat</Code>, або <Code>install-autostart-windows.bat</Code> — щоб міст запускався автоматично під час запуску Windows.
                </Text>
                <Text size="xs">
                  3. Скопіюйте 64-символьний токен спарювання з вікна запуску або файлу <Code>bridge-token</Code> у поле «Токен локального моста» вище та натисніть «Зберегти токен».
                </Text>
                <Text size="xs" c="dimmed">
                  Міст працює на Node.js (LTS), слухає лише 127.0.0.1:17440, перевіряє X-Bridge-Token, підтримує PayLink (Castles, порт 9020), ПриватБанк JSON (порт 2000) та HTTP-шлюзи.
                </Text>
              </Stack>
            </Alert>
          ) : null}

          {terminals.length === 0 ? (
            <Alert color="gray" variant="light">
              Жодного банківського термінала ще не налаштовано. Натисніть «Додати термінал», вкажіть IP (наприклад, 192.168.31.137:9020) і прив’яжіть до ФОПа.
            </Alert>
          ) : (
            <div className="fiscal-register-list">
              {terminals.map((term) => {
                const ping = pingStatusById[term.id]
                return (
                  <div key={term.id} className="fiscal-register-card" data-active={term.enabled}>
                    <div className="fiscal-register-main">
                      <div className="fiscal-register-title-row">
                        <span className="fiscal-register-title">{term.label}</span>
                        <TableChip
                          dot
                          tone={term.enabled ? 'success' : 'neutral'}
                          value={term.enabled ? 'Увімкнено' : 'Вимкнено'}
                        />
                        {term.autoSendOnCard && term.enabled ? (
                          <TableChip dot tone="success" value="Авто на касі" />
                        ) : null}
                        {ping ? (
                          <TableChip dot tone={ping.ok ? 'success' : 'danger'} value={ping.ok ? 'На зв’язку' : 'Немає зв’язку'} />
                        ) : null}
                      </div>
                      <div className="fiscal-register-meta">
                        {term.organization ? <div>Організація: {term.organization}</div> : null}
                        <div>
                          {driverLabel(term.driver)} · <Code>{term.host}:{term.port}</Code>
                          {term.model ? ` · ${term.model}` : ''}
                        </div>
                        {term.deviceId ? <div>UID: {term.deviceId}</div> : null}
                        {ping && !ping.ok ? <Text size="xs" c="red.7">{ping.text}</Text> : null}
                      </div>
                    </div>

                    <div className="fiscal-register-actions">
                      <Group gap={6} wrap="nowrap">
                        <Button
                          size="xs"
                          variant="default"
                          leftSection={<IconWifi size={14} />}
                          loading={pingingId === term.id}
                          onClick={() => void handleQuickPing(term)}
                        >
                          Перевірити
                        </Button>
                        <Button
                          size="xs"
                          variant="default"
                          leftSection={<IconSettings size={14} />}
                          onClick={() => setEditing({ mode: 'edit', terminal: term })}
                        >
                          Налаштувати
                        </Button>
                      </Group>
                    </div>
                  </div>
                )
              })}
            </div>
          )}

          {missingOrgs.length > 0 ? (
            <div>
              <Text size="xs" c="dimmed" mb={6}>
                Швидко додати термінал для ФОПа:
              </Text>
              <Group gap="xs" wrap="wrap">
                {missingOrgs.map((org) => (
                  <Button
                    key={org.id}
                    size="xs"
                    variant="light"
                    radius="xl"
                    leftSection={<IconPlus size={13} />}
                    onClick={() => setEditing({ mode: 'new', presetOrg: org })}
                  >
                    {org.title}
                  </Button>
                ))}
              </Group>
            </div>
          ) : null}
        </Stack>
      </SettingsCard>

      {editing ? (
        <PosTerminalModal
          revision={data.revision}
          initial={editing.mode === 'edit' ? editing.terminal : undefined}
          presetOrg={editing.mode === 'new' ? editing.presetOrg : undefined}
          organizations={organizations}
          onClose={() => setEditing(null)}
          onSaved={(next) => {
            onSaved(next)
            notifyPosTerminalsChanged()
            setEditing(null)
          }}
        />
      ) : null}
    </>
  )
}

function PosTerminalModal({
  revision,
  initial,
  presetOrg,
  organizations,
  onClose,
  onSaved,
}: {
  revision: string | null
  initial?: PosTerminal
  presetOrg?: OrgRef
  organizations: OrgRef[]
  onClose: () => void
  onSaved: (next: PosTerminalsResponse) => void
}) {
  const [id] = useState(() => initial?.id ?? crypto.randomUUID())
  const [orgId, setOrgId] = useState<string | null>(initial?.orgId ?? presetOrg?.id ?? null)
  const [label, setLabel] = useState(initial?.label ?? (presetOrg ? `Термінал · ${shortFopLabel(presetOrg.title)}` : ''))
  const [model, setModel] = useState(initial?.model ?? 'Castles Saturn1000')
  const [driver, setDriver] = useState<PosTerminalDriver>(initial?.driver ?? 'paylink')
  const [transport, setTransport] = useState<PosTerminalTransport>(initial?.transport ?? 'local_bridge')
  const [host, setHost] = useState(initial?.host ?? '192.168.31.137')
  const [port, setPort] = useState<number>(initial?.port ?? defaultPortForDriver(initial?.driver ?? 'paylink'))
  const [deviceId, setDeviceId] = useState(initial?.deviceId ?? '')
  const [merchantId, setMerchantId] = useState(initial?.merchantId ?? '')
  const [bridgeUrl, setBridgeUrl] = useState(initial?.bridgeUrl ?? '')
  const [timeoutSeconds, setTimeoutSeconds] = useState<number>(initial?.timeoutSeconds ?? 90)
  const [autoSendOnCard, setAutoSendOnCard] = useState(initial?.autoSendOnCard ?? true)
  const [enabled, setEnabled] = useState(initial?.enabled ?? true)
  const [discovered, setDiscovered] = useState<DiscoveredTerminalDevice[]>([])
  const [busy, setBusy] = useState<'discover' | 'ping' | 'save' | 'delete' | null>(null)
  const [message, setMessage] = useState<{ error: boolean; text: string } | null>(null)
  const [confirmDeleteOpen, setConfirmDeleteOpen] = useState(false)

  const modalFormId = `pos-terminal-form-${id}`

  function handleDriverChange(next: PosTerminalDriver) {
    const prevDefault = defaultPortForDriver(driver)
    setDriver(next)
    if (port === prevDefault) {
      setPort(defaultPortForDriver(next))
    }
  }

  async function handleDiscover() {
    setBusy('discover')
    setMessage(null)
    try {
      const devices = await discoverTerminalDevices({
        driver,
        transport,
        host: host.trim(),
        port,
        bridgeUrl: bridgeUrl.trim() || null,
      })
      setDiscovered(devices)
      if (devices.length === 0) {
        setMessage({ error: true, text: 'Термінал не повернув список пристроїв. Перевірте IP і порт.' })
        return
      }
      const best = devices.find((d) => d.connected) ?? devices[0]!
      setDeviceId(best.id)
      if (best.model && !model.trim()) setModel(best.model)
      setMessage({
        error: false,
        text: `Знайдено пристроїв: ${devices.length}. Підставлено UID ${best.id} (${best.name}).`,
      })
    } catch (err) {
      setMessage({ error: true, text: err instanceof Error ? err.message : 'Не вдалося знайти термінал.' })
    } finally {
      setBusy(null)
    }
  }

  async function handlePing() {
    setBusy('ping')
    setMessage(null)
    try {
      const res = await pingTerminal({
        driver,
        transport,
        host: host.trim(),
        port,
        deviceId: deviceId.trim() || null,
        merchantId: merchantId.trim() || null,
        bridgeUrl: bridgeUrl.trim() || null,
      })
      if (res.deviceId && !deviceId.trim()) setDeviceId(res.deviceId)
      setMessage({ error: !res.ok, text: res.message })
    } catch (err) {
      setMessage({ error: true, text: err instanceof Error ? err.message : 'Немає зв’язку з терміналом.' })
    } finally {
      setBusy(null)
    }
  }

  async function handleSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy) return
    setBusy('save')
    setMessage(null)
    try {
      const result = await withCsrf((headers) =>
        savePosTerminal(headers, id, {
          revision,
          orgId,
          label: label.trim(),
          model: model.trim() || null,
          driver,
          transport,
          host: host.trim(),
          port,
          deviceId: deviceId.trim() || null,
          merchantId: merchantId.trim() || null,
          bridgeUrl: bridgeUrl.trim() || null,
          timeoutSeconds,
          autoSendOnCard,
          enabled,
        }),
      )
      if (!result.data) {
        setMessage({
          error: true,
          text: Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Не вдалося зберегти термінал.'),
        })
        return
      }
      notifySuccess(`Термінал «${label.trim()}» збережено.`)
      onSaved(result.data)
    } catch {
      setMessage({ error: true, text: 'Немає зв’язку із сервером.' })
    } finally {
      setBusy(null)
    }
  }

  async function handleDelete() {
    if (!initial || busy) return
    setBusy('delete')
    setMessage(null)
    try {
      const result = await withCsrf((headers) => deletePosTerminal(headers, initial.id, revision))
      if (!result.data) {
        setMessage({
          error: true,
          text: Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Не вдалося видалити термінал.'),
        })
        return
      }
      notifySuccess(`Термінал «${initial.label}» видалено.`)
      onSaved(result.data)
    } catch {
      setMessage({ error: true, text: 'Немає зв’язку із сервером.' })
    } finally {
      setBusy(null)
    }
  }

  return (
    <>
      <AppEditorModal
        opened
        title={initial ? `Налаштування термінала · ${initial.label}` : 'Новий банківський термінал'}
        onClose={() => { if (!busy) onClose() }}
        footer={
          <Group justify="space-between" w="100%">
            <div>
              {initial ? (
                <Button
                  variant="subtle"
                  color="red"
                  leftSection={<IconTrash size={14} />}
                  loading={busy === 'delete'}
                  disabled={!!busy}
                  onClick={() => setConfirmDeleteOpen(true)}
                >
                  Видалити
                </Button>
              ) : null}
            </div>
            <Group gap="xs">
              <Button variant="default" disabled={!!busy} onClick={onClose}>
                Скасувати
              </Button>
              <Button type="submit" form={modalFormId} loading={busy === 'save'} disabled={!!busy || !label.trim() || !host.trim()}>
                Зберегти
              </Button>
            </Group>
          </Group>
        }
      >
        <form id={modalFormId} onSubmit={handleSubmit}>
          <Stack gap="sm">
            {message ? (
              <Alert color={message.error ? 'red' : 'teal'} variant="light">
                {message.text}
              </Alert>
            ) : null}

            <Select
              label="Організація (ФОП)"
              description="Каса автоматично обере цей термінал, коли активний відповідний ФОП."
              placeholder="Оберіть ФОП"
              searchable
              filter={smartOptionsFilter}
              clearable
              disabled={!!busy}
              value={orgId}
              data={organizations.map((o) => ({ value: o.id, label: o.title }))}
              onChange={(next) => {
                setOrgId(next)
                if (next && !label.trim()) {
                  const org = organizations.find((o) => o.id === next)
                  if (org) setLabel(`Термінал · ${shortFopLabel(org.title)}`)
                }
              }}
            />

            <Group grow align="flex-start">
              <TextInput
                label="Назва термінала"
                placeholder="Castles 4099 · Валко Віталій"
                required
                maxLength={80}
                disabled={!!busy}
                value={label}
                onChange={(e) => setLabel(e.currentTarget.value)}
              />
              <TextInput
                label="Модель (необов’язково)"
                placeholder="Castles Saturn1000 / PAX / Ingenico"
                maxLength={80}
                disabled={!!busy}
                value={model}
                onChange={(e) => setModel(e.currentTarget.value)}
              />
            </Group>

            <Select
              label="Протокол / драйвер"
              allowDeselect={false}
              disabled={!!busy}
              data={DRIVER_OPTIONS}
              value={driver}
              onChange={(val) => val && handleDriverChange(val as PosTerminalDriver)}
            />

            <Select
              label="Спосіб підключення"
              allowDeselect={false}
              disabled={!!busy}
              data={TRANSPORT_OPTIONS}
              value={transport}
              onChange={(val) => val && setTransport(val as PosTerminalTransport)}
            />

            <Group grow align="flex-start">
              <TextInput
                label="IP-адреса термінала (Wi-Fi / LAN)"
                placeholder="192.168.31.137"
                required
                disabled={!!busy}
                value={host}
                onChange={(e) => setHost(e.currentTarget.value)}
              />
              <NumberInput
                label="Порт"
                min={1}
                max={65535}
                allowDecimal={false}
                required
                disabled={!!busy}
                value={port}
                onChange={(val) => typeof val === 'number' && setPort(val)}
              />
            </Group>

            {driver === 'paylink' ? (
              <Stack gap={6}>
                <TextInput
                  label="UID пристрою в PayLink"
                  placeholder="Автоматично або UUID з PayLink"
                  description="Якщо залишити порожнім — міст сам визначить активний пристрій."
                  maxLength={120}
                  disabled={!!busy}
                  value={deviceId}
                  onChange={(e) => setDeviceId(e.currentTarget.value)}
                />
                {discovered.length > 1 ? (
                  <Select
                    label="Знайдені пристрої на цьому IP"
                    size="xs"
                    data={discovered.map((d) => ({
                      value: d.id,
                      label: `${d.name}${d.connected ? ' (підключено)' : ''} — ${d.id}`,
                    }))}
                    value={deviceId || null}
                    onChange={(val) => val && setDeviceId(val)}
                  />
                ) : null}
              </Stack>
            ) : null}

            {driver === 'privatbank_json' ? (
              <TextInput
                label="Код торговця (Merchant ID, необов’язково)"
                placeholder="Індекс торговця, якщо на терміналі кілька ФОПів"
                maxLength={64}
                disabled={!!busy}
                value={merchantId}
                onChange={(e) => setMerchantId(e.currentTarget.value)}
              />
            ) : null}

            <Group grow align="flex-start">
              {transport === 'local_bridge' ? (
                <TextInput
                  label="Адреса локального моста"
                  placeholder={DEFAULT_BRIDGE_URL}
                  maxLength={200}
                  disabled={!!busy}
                  value={bridgeUrl}
                  onChange={(e) => setBridgeUrl(e.currentTarget.value)}
                />
              ) : null}
              <NumberInput
                label="Час очікування оплати, с"
                min={15}
                max={300}
                allowDecimal={false}
                disabled={!!busy}
                value={timeoutSeconds}
                onChange={(val) => typeof val === 'number' && setTimeoutSeconds(val)}
              />
            </Group>

            <Switch
              label="Увімкнути цей термінал на касі"
              checked={enabled}
              disabled={!!busy}
              onChange={(e) => setEnabled(e.currentTarget.checked)}
            />

            <Switch
              label="Автоматично надсилати суму на термінал під час натискання «Оформити» (оплата карткою)"
              description="Якщо вимкнено — на касі з’явиться окрема кнопка «Надіслати суму на термінал»."
              checked={autoSendOnCard}
              disabled={!!busy || !enabled}
              onChange={(e) => setAutoSendOnCard(e.currentTarget.checked)}
            />

            <Group gap="xs" pt={4}>
              {driver === 'paylink' ? (
                <Button
                  type="button"
                  variant="light"
                  leftSection={<IconRadar size={14} />}
                  loading={busy === 'discover'}
                  disabled={!!busy || !host.trim()}
                  onClick={() => void handleDiscover()}
                >
                  Знайти на терміналі
                </Button>
              ) : null}
              <Button
                type="button"
                variant="default"
                leftSection={<IconCheck size={14} />}
                loading={busy === 'ping'}
                disabled={!!busy || !host.trim()}
                onClick={() => void handlePing()}
              >
                Перевірити зв’язок
              </Button>
            </Group>
          </Stack>
        </form>
      </AppEditorModal>

      <Modal
        opened={confirmDeleteOpen}
        onClose={() => { if (busy !== 'delete') setConfirmDeleteOpen(false) }}
        title="Видалити банківський термінал?"
        size="sm"
      >
        <Stack gap="sm">
          <Text size="sm">
            Термінал <b>{initial?.label}</b> ({initial?.host}:{initial?.port}) буде видалено зі списку.
          </Text>
          <Group justify="flex-end">
            <Button variant="default" disabled={busy === 'delete'} onClick={() => setConfirmDeleteOpen(false)}>
              Скасувати
            </Button>
            <Button
              color="red"
              loading={busy === 'delete'}
              onClick={() => {
                setConfirmDeleteOpen(false)
                void handleDelete()
              }}
            >
              Видалити
            </Button>
          </Group>
        </Stack>
      </Modal>
    </>
  )
}
