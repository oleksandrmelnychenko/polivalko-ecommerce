import { Alert, Button, Popover, Switch, Text, Tooltip } from '@mantine/core'
import { IconChevronDown, IconLock, IconReceipt, IconSettings } from '@tabler/icons-react'
import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import {
  FISCAL_REGISTERS_CHANGED_EVENT,
  getFiscalRegisters,
  getFiscalSettings,
  notifyFiscalRegistersChanged,
  setActivePosFiscalRegisters,
  type FiscalRegister,
} from '@/features/settings/api/settingsApi'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { TableChip } from '@/shared/ui/TableChip'
import { notifySuccess } from '@/shared/ui/notify'
import './fiscal-registers.css'

function computeSummary(registers: FiscalRegister[]) {
  const ecom = registers.find((r) => r.isEcommerce && r.enabled) ?? null
  const activePos = registers.filter((r) => r.activeInPos && r.enabled)
  const activeUnique = registers.filter((r) => r.enabled && (r.isEcommerce || r.activeInPos))

  let label = 'ПРРО · вимк.'
  let countBadge: number | null = null
  let tone: 'success' | 'warning' | 'neutral' = 'neutral'

  if (activePos.length === 1) {
    label = `ПРРО · ${activePos[0].label}`
    tone = 'success'
    if (ecom && ecom.id !== activePos[0].id) {
      countBadge = activeUnique.length
    }
  } else if (activePos.length >= 2) {
    label = `ПРРО · ${activePos.length} каси`
    countBadge = activeUnique.length > activePos.length ? activeUnique.length : null
    tone = 'success'
  } else if (ecom) {
    label = 'ПРРО · лише сайт'
    tone = 'warning'
  }

  const tooltipParts: string[] = []
  if (activePos.length > 0) {
    tooltipParts.push(`Каса: ${activePos.map((r) => r.label).join(', ')}`)
  } else {
    tooltipParts.push('Каса магазину: не обрано')
  }
  if (ecom) {
    tooltipParts.push(`E-commerce: ${ecom.label}`)
  }

  return {
    ecom,
    activePos,
    activeUnique,
    label,
    countBadge,
    tone,
    tooltip: tooltipParts.join(' · '),
  }
}

export function FiscalRegistersControl() {
  const { can } = usePermissions()
  const canManagePayments = can(PermissionKeys.Settings.ManagePayments)
  const query = useApiQuery('fiscal-registers-header', () => getFiscalRegisters(), { staleTime: 60_000 })
  const needsFiscalFallback =
    canManagePayments &&
    Boolean(query.data) &&
    query.data?.stubAvailable === undefined &&
    query.data?.provider === undefined
  const fiscalFallback = useApiQuery('fiscal-settings-header', () => getFiscalSettings(), {
    enabled: needsFiscalFallback,
    staleTime: 60_000,
  })
  const [opened, setOpened] = useState(false)
  const [busyId, setBusyId] = useState<string | null>(null)
  const [error, setError] = useState('')
  const { reload } = query

  useEffect(() => {
    let lastRefreshAt = Date.now()
    const triggerRefresh = () => {
      lastRefreshAt = Date.now()
      reload()
    }
    const onChanged = () => triggerRefresh()
    const onVisible = () => {
      if (document.visibilityState === 'visible' && Date.now() - lastRefreshAt >= 60_000) {
        triggerRefresh()
      }
    }
    const timer = window.setInterval(onVisible, 120_000)
    window.addEventListener(FISCAL_REGISTERS_CHANGED_EVENT, onChanged)
    document.addEventListener('visibilitychange', onVisible)
    return () => {
      window.clearInterval(timer)
      window.removeEventListener(FISCAL_REGISTERS_CHANGED_EVENT, onChanged)
      document.removeEventListener('visibilitychange', onVisible)
    }
  }, [reload])

  const registers = query.data?.registers ?? []
  const isStub = Boolean(
    query.data?.stubAvailable ||
    query.data?.provider?.toLowerCase() === 'stub' ||
    fiscalFallback.data?.stubAvailable ||
    fiscalFallback.data?.provider?.toLowerCase() === 'stub',
  )
  const summary = computeSummary(registers)
  const initialLoading = !query.data && query.status === 'loading'
  const queryFailed = query.status === 'error' || query.status === 'forbidden'
  const initialFailed = !query.data && queryFailed
  const queryErrorText = problemMessage(
    query.problem,
    query.status === 'forbidden' ? 'Недостатньо прав для перегляду ПРРО.' : 'Не вдалося завантажити список ПРРО.',
  )
  const triggerLabel = initialLoading ? 'ПРРО · …' : initialFailed ? 'ПРРО · помилка' : summary.label
  const triggerTone = initialLoading ? 'neutral' : initialFailed ? 'warning' : summary.tone
  const triggerTooltip = initialLoading
    ? 'Завантаження стану ПРРО…'
    : initialFailed
      ? queryErrorText
      : summary.tooltip

  function openPopover() {
    setError('')
    setOpened(true)
    reload()
  }

  function closePopover() {
    setOpened(false)
  }

  function togglePopover() {
    if (opened) closePopover()
    else openPopover()
  }

  async function applyActiveIds(nextIds: string[], triggerId: string) {
    if (busyId || !query.data) return
    setBusyId(triggerId)
    setError('')
    try {
      const result = await withCsrf((headers) =>
        setActivePosFiscalRegisters(headers, {
          revision: query.data?.revision ?? null,
          activePosRegisterIds: nextIds,
        }),
      )
      if (result.response.status === 409) {
        reload()
        setError('Список ПРРО щойно змінив інший працівник. Повторіть перемикання.')
        return
      }
      if (!result.data) {
        const msg = Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Не вдалося перемкнути ПРРО.')
        setError(msg)
        return
      }
      query.setData(result.data)
      notifyFiscalRegistersChanged()
      const nextSummary = computeSummary(result.data.registers)
      notifySuccess(
        nextSummary.activePos.length > 0
          ? `Активні ПРРО на касі: ${nextSummary.activePos.map((r) => r.label).join(', ')}`
          : 'Касові ПРРО вимкнено (e-commerce працює без змін).',
      )
    } catch {
      setError('Немає зв’язку із сервером. Спробуйте ще раз.')
    } finally {
      setBusyId(null)
    }
  }

  function toggleRegister(reg: FiscalRegister, checked: boolean) {
    const currentIds = registers.filter((r) => r.activeInPos && r.enabled).map((r) => r.id)
    const nextIds = checked ? [...new Set([...currentIds, reg.id])] : currentIds.filter((id) => id !== reg.id)
    void applyActiveIds(nextIds, reg.id)
  }

  function setSingleRegister(reg: FiscalRegister) {
    void applyActiveIds([reg.id], reg.id)
  }

  return (
    <Popover
      opened={opened}
      onChange={(next) => (next ? openPopover() : closePopover())}
      trapFocus
      returnFocus
      position="bottom-end"
      width={380}
      shadow="md"
      radius="lg"
      withinPortal
    >
      <Popover.Target>
        <Tooltip label={triggerTooltip} openDelay={350} position="bottom" disabled={opened}>
          <button
            type="button"
            className="fiscal-header-trigger"
            aria-haspopup="dialog"
            aria-expanded={opened}
            aria-label={triggerTooltip}
            onClick={togglePopover}
          >
            <span className="fiscal-header-dot" data-tone={triggerTone} aria-hidden="true" />
            <IconReceipt size={16} aria-hidden="true" />
            <span className="fiscal-header-label">{triggerLabel}</span>
            {!initialLoading && !initialFailed && summary.countBadge ? (
              <span className="fiscal-header-count">{summary.countBadge}</span>
            ) : null}
            <IconChevronDown size={13} aria-hidden="true" />
          </button>
        </Tooltip>
      </Popover.Target>

      <Popover.Dropdown className="fiscal-popover" style={{ maxWidth: 'calc(100vw - 24px)' }}>
        <div className="fiscal-popover-head">
          <h4 className="fiscal-popover-title">Активні ПРРО (Checkbox)</h4>
          <div style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
            {isStub ? <TableChip tone="warning" value="Тест (Stub)" /> : null}
            <TableChip
              dot
              tone={summary.activeUnique.length > 0 ? 'success' : 'neutral'}
              value={`Активних: ${summary.activeUnique.length}`}
            />
          </div>
        </div>

        {error ? (
          <Alert color="red" variant="light" mb="xs" p="xs" role="alert">
            <Text size="xs">{error}</Text>
          </Alert>
        ) : null}

        {queryFailed && registers.length > 0 ? (
          <Alert color="orange" variant="light" mb="xs" p="xs" role="alert">
            <Text size="xs">{queryErrorText}</Text>
            {query.status === 'error' ? (
              <Button size="compact-xs" variant="default" mt={6} loading={query.isFetching} onClick={reload}>
                Спробувати знову
              </Button>
            ) : null}
          </Alert>
        ) : null}

        {summary.ecom ? (
          <div className="fiscal-ecom-banner">
            <div className="fiscal-ecom-meta">
              <strong>E-commerce · {summary.ecom.label}</strong>
              <small>
                {summary.ecom.organization ?? 'Онлайн-замовлення сайту'}
                {summary.ecom.fiscalNumber ? ` · ФН ${summary.ecom.fiscalNumber}` : ''}
              </small>
            </div>
            <TableChip tone="success" value="Завжди активний" />
          </div>
        ) : null}

        {initialLoading ? (
          <Text size="xs" c="dimmed">Завантаження списку ПРРО…</Text>
        ) : initialFailed ? (
          <Alert color="red" variant="light" p="xs" role="alert">
            <Text size="xs">{queryErrorText}</Text>
            {query.status === 'error' ? (
              <Button size="compact-xs" variant="default" mt={6} loading={query.isFetching} onClick={reload}>
                Спробувати знову
              </Button>
            ) : null}
          </Alert>
        ) : registers.length === 0 ? (
          <div>
            <Text size="xs" c="dimmed">Ще не додано жодного ПРРО Checkbox. Додайте ключі ФОПів у налаштуваннях.</Text>
            {canManagePayments ? (
              <Button
                component={Link}
                to="/settings/payments?section=fiscal"
                size="compact-xs"
                variant="light"
                leftSection={<IconSettings size={13} />}
                mt={8}
                onClick={closePopover}
              >
                Налаштувати
              </Button>
            ) : null}
          </div>
        ) : (
          <div className="fiscal-pos-list">
            {registers.map((reg) => {
              const hasKeys = reg.hasLicenseKey && reg.hasPassword && !!reg.cashierLogin
              const isStubOnly = isStub && !hasKeys
              const canToggle = reg.enabled && (hasKeys || isStub)
              const isOnlyActive = reg.activeInPos && summary.activePos.length === 1
              return (
                <div key={reg.id} className="fiscal-pos-row" data-active={reg.activeInPos && canToggle}>
                  <div className="fiscal-pos-info">
                    <strong>
                      {reg.label}
                      {reg.isEcommerce ? ' · сайт' : ''}
                    </strong>
                    <small>
                      {reg.organization ?? 'ФОП не вказано'}
                      {reg.fiscalNumber
                        ? ` · ФН ${reg.fiscalNumber}`
                        : isStubOnly
                          ? ' · Тест (Stub)'
                          : canToggle
                            ? ''
                            : !reg.enabled && hasKeys
                              ? ' · вимкнено'
                              : ' · потрібні ключі'}
                    </small>
                  </div>
                  <div className="fiscal-pos-controls">
                    {canToggle ? (
                      <>
                        {isStubOnly && isOnlyActive ? <TableChip tone="warning" value="Тест (Stub)" /> : null}
                        {!isOnlyActive ? (
                          <Button
                            size="compact-xs"
                            variant="subtle"
                            disabled={!!busyId}
                            loading={busyId === reg.id}
                            onClick={() => setSingleRegister(reg)}
                          >
                            Лише цей
                          </Button>
                        ) : null}
                        <Switch
                          size="sm"
                          aria-label={`Активний на касі: ${reg.label}`}
                          checked={reg.activeInPos}
                          disabled={!!busyId}
                          onChange={(e) => toggleRegister(reg, e.currentTarget.checked)}
                        />
                      </>
                    ) : (
                      <TableChip
                        tone={isStubOnly ? 'warning' : 'neutral'}
                        value={isStubOnly ? 'Тест (Stub)' : hasKeys ? 'Вимкнено' : 'Без ключів'}
                      />
                    )}
                  </div>
                </div>
              )
            })}
          </div>
        )}

        <div className="fiscal-popover-foot">
          <Text size="xs" c="dimmed" style={{ display: 'inline-flex', alignItems: 'center', gap: 4 }}>
            <IconLock size={12} aria-hidden="true" />
            E-commerce не вимикається
          </Text>
          {canManagePayments ? (
            <Button
              component={Link}
              to="/settings/payments?section=fiscal"
              size="compact-xs"
              variant="subtle"
              leftSection={<IconSettings size={13} />}
              onClick={closePopover}
            >
              Налаштувати
            </Button>
          ) : null}
        </div>
      </Popover.Dropdown>
    </Popover>
  )
}
