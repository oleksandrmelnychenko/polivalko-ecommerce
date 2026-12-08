import { Alert, Button, Checkbox, Group, Modal, Select, Stack, Switch, Text, TextInput } from '@mantine/core'
import { IconCheck, IconPlus, IconSettings, IconTrash } from '@tabler/icons-react'
import { useState, type FormEvent } from 'react'
import { formatDateTime } from '@polivalko/shared/lib/format'
import { usePermissions } from '@/features/auth'
import { useRegister } from '@/shared/api/accounting'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { TableChip } from '@/shared/ui/TableChip'
import { notifySuccess } from '@/shared/ui/notify'
import {
  checkFiscalRegister,
  deleteFiscalRegister,
  notifyFiscalRegistersChanged,
  saveFiscalRegister,
  type FiscalRegister,
  type FiscalRegistersResponse,
} from '../api/settingsApi'
import { SettingsCard } from './SettingsSplit'

type OrgRef = { id: string; title: string }

function shortFopLabel(title: string): string {
  const cleaned = title.replace(/^ФОП\s+/i, '').trim()
  const parts = cleaned.split(/\s+/)
  if (parts.length >= 2) return `${parts[0]} ${parts[1]}`
  return cleaned || title
}

export function FiscalRegistersSection({
  data,
  stubAvailable,
  onSaved,
}: {
  data: FiscalRegistersResponse
  stubAvailable: boolean
  onSaved: (next: FiscalRegistersResponse) => void
}) {
  const { can } = usePermissions()
  const refs = useRegister<{ organizations: OrgRef[] }>('references', can(PermissionKeys.Accounting.View))
  const organizations = [...(refs.data?.organizations ?? [])].sort((a, b) => a.title.localeCompare(b.title, 'uk'))
  const [editing, setEditing] = useState<{ mode: 'edit'; register: FiscalRegister } | { mode: 'new'; presetOrg?: OrgRef } | null>(null)

  const registers = data.registers
  const isStub = stubAvailable || data.stubAvailable === true || data.provider?.toLowerCase() === 'stub'
  const connectedOrgIds = new Set(registers.map((r) => r.orgId).filter((id): id is string => !!id))
  const missingOrgs = organizations.filter((o) => !connectedOrgIds.has(o.id))
  const hasEnabled = registers.some((r) => r.enabled)

  return (
    <>
      <SettingsCard
        title="Підключені каси (ПРРО по ФОПах)"
        actions={
          <Button
            size="xs"
            radius="xl"
            leftSection={<IconPlus size={14} />}
            onClick={() => setEditing({ mode: 'new' })}
          >
            Додати ПРРО
          </Button>
        }
      >
        <Stack gap="md">
          {isStub && !hasEnabled ? (
            <p className="settings-muted" style={{ margin: 0 }}>
              На цьому сервері працює тестовий режим (Stub): ПРРО можна ввімкнути без ключів Checkbox, чеки видаватимуться з номером TEST-…
            </p>
          ) : null}

          {registers.length === 0 ? (
            <Alert color="gray" variant="light">
              Жодного ПРРО ще не додано. Натисніть «Додати ПРРО», щоб підключити касу Checkbox.
            </Alert>
          ) : (
            <div className="fiscal-register-list">
              {registers.map((reg) => {
                const hasKeys = reg.hasLicenseKey && reg.hasPassword && !!reg.cashierLogin
                return (
                  <div
                    key={reg.id}
                    className="fiscal-register-card"
                    data-active={reg.enabled && (reg.isEcommerce || reg.activeInPos)}
                  >
                    <div className="fiscal-register-main">
                      <div className="fiscal-register-title-row">
                        <span className="fiscal-register-title">{reg.label}</span>
                        {reg.isEcommerce ? (
                          <TableChip dot tone={reg.enabled ? 'success' : 'warning'} value="E-commerce · сайт" />
                        ) : null}
                        {reg.activeInPos && reg.enabled ? (
                          <TableChip dot tone="success" value="Активний на касі" />
                        ) : null}
                        {reg.enabled && !hasKeys && isStub ? (
                          <TableChip dot tone="warning" value="Тест (Stub)" />
                        ) : null}
                        {!reg.enabled ? (
                          <TableChip
                            dot
                            tone={!hasKeys && isStub ? 'warning' : 'neutral'}
                            value={hasKeys ? 'Вимкнено' : isStub ? 'Тест (Stub)' : 'Потрібні ключі'}
                          />
                        ) : null}
                      </div>
                      <div className="fiscal-register-meta">
                        {reg.organization ? <div>Організація: {reg.organization}</div> : null}
                        <div>
                          {reg.fiscalNumber ? `ФН ${reg.fiscalNumber}` : 'Фіскальний номер ще не підтверджено'}
                          {reg.cashierLogin ? ` · касир ${reg.cashierLogin}` : ''}
                          {reg.verifiedAt ? ` · перевірено ${formatDateTime(reg.verifiedAt)}` : ''}
                        </div>
                      </div>
                    </div>

                    <div className="fiscal-register-actions">
                      <Button
                        size="xs"
                        variant="default"
                        leftSection={<IconSettings size={14} />}
                        onClick={() => setEditing({ mode: 'edit', register: reg })}
                      >
                        Налаштувати
                      </Button>
                    </div>
                  </div>
                )
              })}
            </div>
          )}

          {missingOrgs.length > 0 ? (
            <div>
              <Text size="xs" c="dimmed" mb={6}>
                Швидко додати ПРРО для ФОПа:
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
        <FiscalRegisterModal
          revision={data.revision}
          stubAvailable={isStub}
          initial={editing.mode === 'edit' ? editing.register : undefined}
          presetOrg={editing.mode === 'new' ? editing.presetOrg : undefined}
          organizations={organizations}
          onClose={() => setEditing(null)}
          onSaved={(next) => {
            onSaved(next)
            notifyFiscalRegistersChanged()
            setEditing(null)
          }}
        />
      ) : null}
    </>
  )
}

function FiscalRegisterModal({
  revision,
  stubAvailable,
  initial,
  presetOrg,
  organizations,
  onClose,
  onSaved,
}: {
  revision: string | null
  stubAvailable: boolean
  initial?: FiscalRegister
  presetOrg?: OrgRef
  organizations: OrgRef[]
  onClose: () => void
  onSaved: (next: FiscalRegistersResponse) => void
}) {
  const [id] = useState(() => initial?.id ?? crypto.randomUUID())
  const [orgId, setOrgId] = useState<string | null>(initial?.orgId ?? presetOrg?.id ?? null)
  const [label, setLabel] = useState(initial?.label ?? (presetOrg ? shortFopLabel(presetOrg.title) : ''))
  const [isEcommerce, setIsEcommerce] = useState(initial?.isEcommerce ?? false)
  const [enabled, setEnabled] = useState(initial?.enabled ?? false)
  const [activeInPos, setActiveInPos] = useState(initial?.activeInPos ?? false)
  const [licenseKey, setLicenseKey] = useState('')
  const [cashierLogin, setCashierLogin] = useState('')
  const [cashierPassword, setCashierPassword] = useState('')
  const [clearKeys, setClearKeys] = useState(false)
  const [busy, setBusy] = useState<'check' | 'save' | 'delete' | null>(null)
  const [message, setMessage] = useState<{ error: boolean; text: string } | null>(null)

  const hasSavedKeys = !!initial && initial.hasLicenseKey && initial.hasPassword && !!initial.cashierLogin && !clearKeys
  const canCheck =
    !busy &&
    !clearKeys &&
    !!(licenseKey || initial?.hasLicenseKey) &&
    !!(cashierLogin || initial?.cashierLogin) &&
    !!(cashierPassword || initial?.hasPassword)

  async function handleCheck() {
    setBusy('check')
    setMessage(null)
    try {
      const result = await withCsrf((headers) =>
        checkFiscalRegister(headers, {
          registerId: initial?.id ?? null,
          licenseKey: licenseKey.trim() || null,
          cashierLogin: cashierLogin.trim() || null,
          cashierPassword: cashierPassword || null,
        }),
      )
      setMessage(
        result.data
          ? { error: false, text: `${result.data.message} Увімкніть ПРРО й натисніть «Зберегти».` }
          : { error: true, text: Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Checkbox не прийняв ключі.') },
      )
    } catch {
      setMessage({ error: true, text: 'Немає зв’язку із сервером.' })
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
        saveFiscalRegister(headers, id, {
          revision,
          orgId,
          label: label.trim(),
          isEcommerce,
          activeInPos: enabled && activeInPos,
          enabled,
          licenseKey: licenseKey.trim() || null,
          cashierLogin: cashierLogin.trim() || null,
          cashierPassword: cashierPassword || null,
          clearKeys,
        }),
      )
      if (!result.data) {
        setMessage({
          error: true,
          text: Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Не вдалося зберегти ПРРО.'),
        })
        return
      }
      notifySuccess(`ПРРО «${label.trim()}» збережено.`)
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
      const result = await withCsrf((headers) => deleteFiscalRegister(headers, initial.id, revision))
      if (!result.data) {
        setMessage({
          error: true,
          text: Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Не вдалося видалити ПРРО.'),
        })
        return
      }
      notifySuccess(`ПРРО «${initial.label}» видалено.`)
      onSaved(result.data)
    } catch {
      setMessage({ error: true, text: 'Немає зв’язку із сервером.' })
    } finally {
      setBusy(null)
    }
  }

  const [confirmDeleteOpen, setConfirmDeleteOpen] = useState(false)
  const modalFormId = `fiscal-register-form-${id}`

  return (
    <>
    <AppEditorModal
      opened
      title={initial ? `Налаштування ПРРО · ${initial.label}` : 'Новий ПРРО Checkbox'}
      onClose={() => { if (!busy) onClose() }}
      footer={
        <Group justify="space-between" w="100%">
          <div>
            {initial && !(initial.isEcommerce && initial.enabled) ? (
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
            <Button type="submit" form={modalFormId} loading={busy === 'save'} disabled={!!busy || !label.trim()}>
              Зберегти
            </Button>
          </Group>
        </Group>
      }
    >
      <form id={modalFormId} onSubmit={handleSubmit}>
        <Stack gap="md">
          {message ? (
            <Alert color={message.error ? 'red' : 'teal'} variant="light">
              {message.text}
            </Alert>
          ) : null}

          <Select
            label="Організація (ФОП)"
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
                if (org) setLabel(shortFopLabel(org.title))
              }
            }}
          />

          <TextInput
            label="Коротка назва (показується в хедері)"
            placeholder="Наприклад: Валко Віталій"
            required
            maxLength={80}
            disabled={!!busy}
            value={label}
            onChange={(e) => setLabel(e.currentTarget.value)}
          />

          <Switch
            label="Увімкнути цей ПРРО Checkbox"
            description={
              stubAvailable && !hasSavedKeys && !licenseKey && !cashierLogin && !cashierPassword
                ? 'У тестовому режимі (Stub) ключі Checkbox не обов’язкові — чеки формуються як TEST-…'
                : undefined
            }
            checked={enabled}
            disabled={!!busy || clearKeys}
            onChange={(e) => {
              const checked = e.currentTarget.checked
              setEnabled(checked)
              if (!checked) setActiveInPos(false)
            }}
          />

          <Switch
            label="Використовувати для E-commerce (онлайн-замовлення сайту)"
            description="E-commerce ПРРО завжди лишається активним для замовлень із сайту незалежно від перемикача каси в хедері."
            checked={isEcommerce}
            disabled={!!busy}
            onChange={(e) => setIsEcommerce(e.currentTarget.checked)}
          />

          <Switch
            label="Активний на касі магазину (POS) зараз"
            description="Також перемикається в один клік у верхній панелі."
            checked={activeInPos}
            disabled={!!busy || !enabled || clearKeys}
            onChange={(e) => setActiveInPos(e.currentTarget.checked)}
          />

          <TextInput
            label="Ключ ліцензії каси"
            type="password"
            autoComplete="new-password"
            value={licenseKey}
            disabled={!!busy || clearKeys}
            placeholder={initial?.hasLicenseKey && !clearKeys ? 'Новий ключ для заміни збереженого' : 'Кабінет Checkbox → Каси → ключ ліцензії'}
            onChange={(e) => setLicenseKey(e.currentTarget.value.trim())}
          />

          <TextInput
            label="Логін касира"
            autoComplete="off"
            value={cashierLogin}
            disabled={!!busy || clearKeys}
            placeholder={initial?.cashierLogin && !clearKeys ? initial.cashierLogin : 'Логін касира в Checkbox'}
            description={initial?.cashierLogin && !clearKeys ? 'Залиште порожнім, щоб лишити збережений.' : undefined}
            onChange={(e) => setCashierLogin(e.currentTarget.value.trim())}
          />

          <TextInput
            label="Пароль касира"
            type="password"
            autoComplete="new-password"
            value={cashierPassword}
            disabled={!!busy || clearKeys}
            placeholder={initial?.hasPassword && !clearKeys ? 'Новий пароль для заміни збереженого' : 'Пароль касира'}
            description="Ключ ліцензії й пароль зберігаються зашифрованими й не повертаються після збереження."
            onChange={(e) => setCashierPassword(e.currentTarget.value)}
          />

          <div>
            <Button
              type="button"
              variant="default"
              leftSection={<IconCheck size={14} />}
              loading={busy === 'check'}
              disabled={!canCheck}
              onClick={() => void handleCheck()}
            >
              Перевірити ключі в Checkbox
            </Button>
          </div>

          {initial?.verifiedAt ? (
            <Text size="xs" c="dimmed">
              Checkbox прийняв ключі {formatDateTime(initial.verifiedAt)}
              {initial.fiscalNumber ? `, каса ${initial.fiscalNumber}` : ''}.
            </Text>
          ) : null}

          {hasSavedKeys || initial?.hasLicenseKey || initial?.hasPassword ? (
            <Checkbox
              label="Видалити збережені ключі цієї каси"
              checked={clearKeys}
              disabled={!!busy}
              onChange={(e) => {
                const checked = e.currentTarget.checked
                setClearKeys(checked)
                if (checked) {
                  setEnabled(false)
                  setActiveInPos(false)
                  setLicenseKey('')
                  setCashierLogin('')
                  setCashierPassword('')
                }
              }}
            />
          ) : null}
        </Stack>
      </form>
    </AppEditorModal>
    <Modal
      opened={confirmDeleteOpen}
      onClose={() => { if (busy !== 'delete') setConfirmDeleteOpen(false) }}
      title="Видалити касу ПРРО?"
      size="sm"
    >
      <Stack gap="sm">
        <Text size="sm">
          Касу <b>{initial?.label}</b> та її збережені ключі Checkbox буде видалено без можливості відновлення.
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
            Видалити ПРРО
          </Button>
        </Group>
      </Stack>
    </Modal>
    </>
  )
}
