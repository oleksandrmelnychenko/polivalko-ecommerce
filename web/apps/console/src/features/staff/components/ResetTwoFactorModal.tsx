import { Button, Stack, Text } from '@mantine/core'
import { useState, type FormEvent } from 'react'
import { TwoFactorCodeInput, useTwoFactorStatus } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { notifySuccess } from '@/shared/ui/notify'
import { resetStaffTwoFactor, type StaffUser } from '../api/staffApi'
import { NETWORK_FAILURE, toFailure, type Failure } from '../lib/problems'
import { FailureAlert } from './FailureAlert'

const CODE_PROBLEMS = new Set(['staff.two_factor_required', 'staff.two_factor_invalid'])

type ResetTwoFactorModalProps = { user: StaffUser; superuser: boolean; onClose: () => void; onSaved: (user: StaffUser) => void }

export function ResetTwoFactorModal({ user, superuser, onClose, onSaved }: ResetTwoFactorModalProps) {
  const [code, setCode] = useState('')
  const [codeError, setCodeError] = useState<string | undefined>()
  const [failure, setFailure] = useState<Failure | null>(null)
  const [busy, setBusy] = useState(false)
  const twoFactor = useTwoFactorStatus(superuser)
  const requiresTwoFactorCode = superuser && twoFactor.data?.enabled === true

  function close() {
    if (!busy) onClose()
  }

  async function submit(event: FormEvent) {
    event.preventDefault()
    const value = code.replaceAll(' ', '')
    if (requiresTwoFactorCode && !value) {
      setCodeError('Введіть код із вашого застосунку-автентифікатора.')
      return
    }
    setBusy(true)
    setFailure(null)
    try {
      const result = await withCsrf((headers) => resetStaffTwoFactor(headers, user.id, requiresTwoFactorCode ? value : null))
      if (result.data) {
        setBusy(false)
        notifySuccess(`Двофакторну перевірку для ${user.displayName} вимкнено, активні сесії завершено.`)
        onSaved(result.data)
        return
      }
      const next = toFailure(result.error, 'Перевірку не скинуто.')
      if (next.code && CODE_PROBLEMS.has(next.code)) {
        setCode('')
        setCodeError(next.detail ?? next.title)
      } else {
        setFailure(next)
      }
    } catch {
      setFailure(NETWORK_FAILURE)
    }
    setBusy(false)
  }

  return (
    <AppModal opened title={`Скинути двофакторну перевірку: ${user.displayName}`} onClose={close} closeOnClickOutside={!busy}>
      <form noValidate onSubmit={submit} aria-label={`Скинути двофакторну перевірку для ${user.userName || user.email}`}>
        <Stack gap="sm">
          <Text size="sm">
            Скиньте перевірку, якщо працівник втратив телефон і резервні коди. Перевірка вимкнеться, активні сесії працівника завершаться. Після входу він
            зможе налаштувати її заново.
          </Text>
          {requiresTwoFactorCode ? (
            <TwoFactorCodeInput
              label="Ваш код підтвердження"
              description="Щоб скинути перевірку адміністратору, введіть код із вашого застосунку-автентифікатора."
              value={code}
              error={codeError}
              disabled={busy || twoFactor.isLoading}
              autoFocus
              onChange={(value) => {
                setCode(value)
                setCodeError(undefined)
              }}
            />
          ) : null}
          <FailureAlert failure={failure} />
        </Stack>
        <AppModalFooter>
          <Button variant="default" disabled={busy} onClick={close}>
            Скасувати
          </Button>
          <Button type="submit" color="red" loading={busy}>
            Скинути перевірку
          </Button>
        </AppModalFooter>
      </form>
    </AppModal>
  )
}
