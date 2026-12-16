import { Button, Group, PasswordInput, Stack, Text, TextInput } from '@mantine/core'
import { IconCopy, IconKey } from '@tabler/icons-react'
import { useState, type FormEvent } from 'react'
import { TwoFactorCodeInput, useTwoFactorStatus } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import type { StaffRole } from '@/shared/auth/permissionsApi'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { createStaffUser, updateStaffUser, type StaffUser } from '../api/staffApi'
import { extraFieldMessages, NETWORK_FAILURE, PASSWORD_HELP, toFailure, type Failure } from '../lib/problems'
import { defaultRoleId } from '../lib/roleText'
import { FailureAlert } from './FailureAlert'
import { RoleSelect } from './RoleSelect'

const CREATE_FIELDS = ['userName', 'email', 'displayName', 'roleId', 'password', 'twoFactorCode'] as const
const EDIT_FIELDS = ['email', 'displayName', 'roleId', 'twoFactorCode'] as const
const CODE_PROBLEMS = new Set(['staff.two_factor_required', 'staff.two_factor_invalid'])

const PASSWORD_UPPER = 'ABCDEFGHJKLMNPQRSTUVWXYZ'
const PASSWORD_LOWER = 'abcdefghijkmnopqrstuvwxyz'
const PASSWORD_DIGITS = '23456789'
const PASSWORD_SPECIAL = '!@#$%&*'
const PASSWORD_ALL = PASSWORD_UPPER + PASSWORD_LOWER + PASSWORD_DIGITS + PASSWORD_SPECIAL
const GENERATED_PASSWORD_LENGTH = 14

function secureRandomIndex(max: number): number {
  const limit = Math.floor(0x1_0000_0000 / max) * max
  const buffer = new Uint32Array(1)
  let value = 0
  do {
    crypto.getRandomValues(buffer)
    value = buffer[0]
  } while (value >= limit)
  return value % max
}

function generateStrongPassword(): string {
  const chars = [
    PASSWORD_UPPER[secureRandomIndex(PASSWORD_UPPER.length)],
    PASSWORD_LOWER[secureRandomIndex(PASSWORD_LOWER.length)],
    PASSWORD_DIGITS[secureRandomIndex(PASSWORD_DIGITS.length)],
    PASSWORD_SPECIAL[secureRandomIndex(PASSWORD_SPECIAL.length)],
  ]
  while (chars.length < GENERATED_PASSWORD_LENGTH) {
    chars.push(PASSWORD_ALL[secureRandomIndex(PASSWORD_ALL.length)])
  }
  for (let i = chars.length - 1; i > 0; i -= 1) {
    const j = secureRandomIndex(i + 1)
    const tmp = chars[i]
    chars[i] = chars[j]
    chars[j] = tmp
  }
  return chars.join('')
}

type StaffUserModalProps = {
  user: StaffUser | null
  roles: readonly StaffRole[]
  rolesLoading: boolean
  canGrantSuperuser: boolean
  onClose: () => void
  onSaved: (user: StaffUser) => void
}

export function StaffUserModal({ user, roles, rolesLoading, canGrantSuperuser, onClose, onSaved }: StaffUserModalProps) {
  const editing = user !== null
  const [userName, setUserName] = useState(user?.userName ?? '')
  const [email, setEmail] = useState(user?.email ?? '')
  const [displayName, setDisplayName] = useState(user?.displayName ?? '')
  const [chosenRole, setChosenRole] = useState<string | null>(user?.roleId ?? null)
  const [password, setPassword] = useState('')
  const [passwordVisible, setPasswordVisible] = useState(false)
  const [twoFactorCode, setTwoFactorCode] = useState('')
  const [failure, setFailure] = useState<Failure | null>(null)
  const [busy, setBusy] = useState(false)
  const roleId = chosenRole ?? defaultRoleId(roles)
  const errors = failure?.fields ?? {}
  const grantsSuperuser = Boolean(roles.find((role) => role.id === roleId)?.isSuperuser) && roleId !== user?.roleId
  const twoFactor = useTwoFactorStatus(grantsSuperuser)
  const requiresTwoFactorCode = grantsSuperuser && twoFactor.data?.enabled === true

  function clearField(field: string) {
    setFailure((current) => {
      if (!current || !current.fields[field]) return current
      const nextFields = { ...current.fields }
      delete nextFields[field]
      const hasAnyField = Object.values(nextFields).some(Boolean)
      if (!hasAnyField && !current.detail && current.code === 'validation.failed') return null
      return { ...current, fields: nextFields }
    })
  }

  function close() {
    if (!busy) onClose()
  }

  function handleGeneratePassword() {
    setPassword(generateStrongPassword())
    setPasswordVisible(true)
    clearField('password')
  }

  async function handleCopyCredentials() {
    const login = userName.trim() || email.trim()
    if (!login || !password) return
    const lines = [
      `Логін: ${login}`,
      ...(email.trim() && email.trim().toLowerCase() !== login.toLowerCase() ? [`Ел. пошта: ${email.trim()}`] : []),
      `Пароль: ${password}`,
    ]
    try {
      await navigator.clipboard.writeText(lines.join('\n'))
      notifySuccess('Доступи скопійовано в буфер обміну.')
    } catch {
      notifyError('Не вдалося скопіювати доступи.')
    }
  }

  async function submit(event: FormEvent) {
    event.preventDefault()
    const code = requiresTwoFactorCode ? twoFactorCode.replaceAll(' ', '') || null : null
    if (requiresTwoFactorCode && !code) {
      setFailure({ title: '', fields: { twoFactorCode: 'Введіть код із вашого застосунку-автентифікатора.' } })
      return
    }
    setBusy(true)
    setFailure(null)
    try {
      const trimmedUserName = userName.trim()
      const result = user
        ? await withCsrf((headers) =>
            updateStaffUser(headers, user.id, {
              displayName: displayName.trim(),
              email: email.trim(),
              roleId: roleId || null,
              twoFactorCode: code,
            }),
          )
        : await withCsrf((headers) =>
            createStaffUser(headers, {
              userName: trimmedUserName || null,
              email: email.trim(),
              displayName: displayName.trim(),
              roleId: roleId || null,
              password,
              twoFactorCode: code,
            }),
          )
      if (result.data) {
        setBusy(false)
        notifySuccess(
          user ? `Дані працівника ${result.data.displayName} збережено.` : `Працівника ${result.data.displayName} додано. Передайте йому логін і пароль особисто.`,
        )
        onSaved(result.data)
        return
      }
      const next = toFailure(result.error, user ? 'Зміни не збережено.' : 'Працівника не додано.')
      if (next.code && CODE_PROBLEMS.has(next.code)) {
        setTwoFactorCode('')
        setFailure({ title: '', fields: { twoFactorCode: next.detail ?? next.title } })
      } else {
        setFailure(next)
      }
    } catch {
      setFailure(NETWORK_FAILURE)
    }
    setBusy(false)
  }

  const shown = editing ? EDIT_FIELDS : CREATE_FIELDS

  return (
    <AppModal opened title={user ? `Дані працівника: ${user.displayName}` : 'Новий працівник'} onClose={close} closeOnClickOutside={!busy}>
      <form noValidate onSubmit={submit} aria-label={user ? `Дані працівника ${user.userName || user.email}` : 'Новий працівник'}>
        <Stack gap="sm">
          {user ? (
            <Text size="sm" c="dimmed">
              Логін для входу: <strong>{user.userName || user.email}</strong>
            </Text>
          ) : (
            <>
              <Text size="xs" c="dimmed">
                Працівники можуть мати спільну робочу пошту (наприклад, shop.polivalko@gmail.com) — задайте кожному окремий логін для входу.
              </Text>
              <TextInput
                label="Логін для входу"
                description="Унікальний логін (латиниця, цифри, наприклад olena або manager2). Якщо порожньо — логіном стане адреса ел. пошти."
                placeholder="Наприклад: olena або manager2"
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
                maxLength={100}
                value={userName}
                error={errors.userName || undefined}
                onChange={(event) => {
                  setUserName(event.currentTarget.value)
                  clearField('userName')
                }}
                data-autofocus
              />
            </>
          )}
          <TextInput
            label="Робоча ел. пошта"
            description="Може повторюватися для кількох працівників."
            placeholder="shop.polivalko@gmail.com"
            type="email"
            autoComplete="off"
            maxLength={200}
            value={email}
            error={errors.email || undefined}
            onChange={(event) => {
              setEmail(event.currentTarget.value)
              clearField('email')
            }}
          />
          <TextInput
            label="Ім'я"
            description={user ? undefined : 'Видно в історії замовлень і журналі.'}
            autoComplete="off"
            maxLength={100}
            value={displayName}
            error={errors.displayName || undefined}
            onChange={(event) => {
              setDisplayName(event.currentTarget.value)
              clearField('displayName')
            }}
            data-autofocus={user ? true : undefined}
          />
          <RoleSelect
            roles={roles}
            value={roleId}
            loading={rolesLoading}
            canGrantSuperuser={canGrantSuperuser}
            description={user ? 'Зміна ролі завершує активні сесії працівника.' : undefined}
            error={errors.roleId || undefined}
            onChange={(value) => {
              setChosenRole(value)
              clearField('roleId')
            }}
          />
          {user ? null : (
            <Stack gap={6}>
              <PasswordInput
                label="Початковий пароль"
                description={PASSWORD_HELP}
                autoComplete="new-password"
                visible={passwordVisible}
                onVisibilityChange={setPasswordVisible}
                value={password}
                error={errors.password || undefined}
                onChange={(event) => {
                  setPassword(event.currentTarget.value)
                  clearField('password')
                }}
              />
              <Group gap="xs" wrap="wrap">
                <Button
                  type="button"
                  size="xs"
                  variant="default"
                  leftSection={<IconKey size={14} />}
                  disabled={busy}
                  onClick={handleGeneratePassword}
                >
                  Згенерувати пароль
                </Button>
                <Button
                  type="button"
                  size="xs"
                  variant="light"
                  leftSection={<IconCopy size={14} />}
                  disabled={busy || !(userName.trim() || email.trim()) || !password}
                  onClick={() => void handleCopyCredentials()}
                >
                  Копіювати доступи
                </Button>
              </Group>
            </Stack>
          )}
          {requiresTwoFactorCode ? (
            <TwoFactorCodeInput
              label="Ваш код підтвердження"
              description="У вас увімкнено двофакторну перевірку — підтвердьте призначення ролі адміністратора кодом із застосунку."
              value={twoFactorCode}
              error={errors.twoFactorCode || undefined}
              disabled={busy || twoFactor.isLoading}
              onChange={(value) => {
                setTwoFactorCode(value)
                clearField('twoFactorCode')
              }}
            />
          ) : null}
          <FailureAlert failure={failure} extra={extraFieldMessages(failure, shown)} />
        </Stack>
        <AppModalFooter>
          <Button variant="default" disabled={busy} onClick={close}>
            Скасувати
          </Button>
          <Button type="submit" loading={busy}>
            {user ? 'Зберегти зміни' : 'Додати працівника'}
          </Button>
        </AppModalFooter>
      </form>
    </AppModal>
  )
}
