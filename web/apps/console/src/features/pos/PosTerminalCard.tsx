import { ActionIcon, Alert, Button, Group, Select, Stack, Text, Tooltip } from '@mantine/core'
import { IconCheck, IconCreditCardPay, IconSettings, IconX } from '@tabler/icons-react'
import { forwardRef, useCallback, useEffect, useImperativeHandle, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  getPosTerminals,
  POS_TERMINALS_CHANGED_EVENT,
  type PosTerminal,
} from '@/shared/api/posTerminals'
import {
  abortTerminalOperation,
  chargeTerminal,
  formatTerminalReceiptSummary,
  resolveTerminalForOrg,
  type TerminalSaleReceipt,
} from '@/shared/lib/terminalClient'

export type PosTerminalHandle = {
  /**
   * Ensures card payment has been approved by the active terminal when autoSendOnCard is enabled.
   * Returns true if checkout may proceed, false if terminal declined/failed/cancelled.
   */
  ensureChargedForCheckout: (amountUah: number) => Promise<boolean>
  isCharging: () => boolean
}

type ApprovedState = {
  saleId: string
  amountUah: number
  terminalId: string
  receipt: TerminalSaleReceipt
}

const uahFormat = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

export const PosTerminalCard = forwardRef<
  PosTerminalHandle,
  {
    saleId: string
    orgId: string | null | undefined
    cardAmount: number
    disabled?: boolean
    onApproved?: (receipt: TerminalSaleReceipt) => void
    onManualCheckout?: () => void
  }
>(function PosTerminalCard({ saleId, orgId, cardAmount, disabled, onApproved, onManualCheckout }, ref) {
  const terminalsQuery = useApiQuery('pos-terminals', () => getPosTerminals())
  const reloadTerminals = terminalsQuery.reload

  useEffect(() => {
    const onChanged = () => reloadTerminals()
    window.addEventListener(POS_TERMINALS_CHANGED_EVENT, onChanged)
    return () => window.removeEventListener(POS_TERMINALS_CHANGED_EVENT, onChanged)
  }, [reloadTerminals])

  const enabledTerminals = useMemo(
    () => (terminalsQuery.data?.terminals ?? []).filter((t) => t.enabled),
    [terminalsQuery.data],
  )

  const autoTerminal = useMemo(
    () => resolveTerminalForOrg(enabledTerminals, orgId),
    [enabledTerminals, orgId],
  )

  const [manualTerminalId, setManualTerminalId] = useState<string | null>(null)
  const activeTerminal: PosTerminal | null = useMemo(() => {
    if (manualTerminalId) {
      const found = enabledTerminals.find((t) => t.id === manualTerminalId)
      if (found) return found
    }
    return autoTerminal ?? enabledTerminals[0] ?? null
  }, [autoTerminal, enabledTerminals, manualTerminalId])

  const [charging, setCharging] = useState(false)
  const [errorText, setErrorText] = useState<string | null>(null)
  const [approved, setApproved] = useState<ApprovedState | null>(null)
  const abortRef = useRef<AbortController | null>(null)
  const chargingRef = useRef(false)
  const activeOpIdRef = useRef<string | null>(null)

  const normalizedAmount = Math.round(cardAmount * 100) / 100
  const isAlreadyApproved =
    approved !== null &&
    approved.saleId === saleId &&
    approved.amountUah === normalizedAmount

  // Reset terminal error/approval when starting a new sale
  useEffect(() => {
    setErrorText(null)
    setApproved((prev) => (prev && prev.saleId === saleId ? prev : null))
  }, [saleId])

  const handleCharge = useCallback(
    async (amountToCharge: number): Promise<boolean> => {
      if (!activeTerminal || amountToCharge <= 0 || chargingRef.current) return false
      const rounded = Math.round(amountToCharge * 100) / 100
      if (approved && approved.saleId === saleId && approved.amountUah === rounded) {
        return true
      }

      const opId = `${saleId}:${Math.round(rounded * 100)}`
      const controller = new AbortController()
      abortRef.current = controller
      activeOpIdRef.current = opId
      chargingRef.current = true
      setCharging(true)
      setErrorText(null)

      try {
        const receipt = await chargeTerminal(activeTerminal, rounded, opId, controller.signal)
        setApproved({ saleId, amountUah: rounded, terminalId: activeTerminal.id, receipt })
        notifySuccess(`Термінал «${activeTerminal.label}»: оплачено ${uahFormat.format(rounded)} ₴`)
        onApproved?.(receipt)
        return true
      } catch (err) {
        const msg = err instanceof Error ? err.message : 'Не вдалося провести оплату на терміналі.'
        setErrorText(msg)
        notifyError(msg)
        return false
      } finally {
        chargingRef.current = false
        abortRef.current = null
        activeOpIdRef.current = null
        setCharging(false)
      }
    },
    [activeTerminal, approved, onApproved, saleId],
  )

  const handleAbort = useCallback(() => {
    const opId = activeOpIdRef.current
    abortRef.current?.abort()
    if (activeTerminal && opId) {
      void abortTerminalOperation(activeTerminal, opId)
    }
  }, [activeTerminal])

  useImperativeHandle(
    ref,
    () => ({
      async ensureChargedForCheckout(amountUah: number) {
        const rounded = Math.round(amountUah * 100) / 100
        if (rounded <= 0) return true
        if (!activeTerminal || !activeTerminal.autoSendOnCard) return true
        if (approved && approved.saleId === saleId && approved.amountUah === rounded) return true
        return handleCharge(rounded)
      },
      isCharging: () => chargingRef.current,
    }),
    [activeTerminal, approved, handleCharge, saleId],
  )

  if (cardAmount <= 0) return null

  if (enabledTerminals.length === 0) {
    return (
      <div
        style={{
          padding: '8px 10px',
          borderRadius: 8,
          border: '1px dashed var(--app-line)',
          background: 'var(--mantine-color-gray-0)',
        }}
      >
        <Group justify="space-between" align="center" gap="xs" wrap="nowrap">
          <Text size="xs" c="dimmed">
            Банківський термінал не підключено — введіть суму на терміналі вручну або налаштуйте в конфігураторі.
          </Text>
          <Button
            component={Link}
            to="/settings/payments?section=terminals"
            size="compact-xs"
            variant="subtle"
            leftSection={<IconSettings size={13} />}
          >
            Конфігуратор
          </Button>
        </Group>
      </div>
    )
  }

  return (
    <div
      style={{
        padding: '8px 10px',
        borderRadius: 8,
        border: isAlreadyApproved
          ? '1px solid var(--mantine-color-teal-4)'
          : '1px solid var(--app-line)',
        background: isAlreadyApproved ? 'rgba(18, 184, 134, 0.06)' : 'var(--mantine-color-gray-0)',
      }}
    >
      <Stack gap={6}>
        <Group justify="space-between" align="center" gap={6} wrap="nowrap">
          <Group gap={6} wrap="nowrap" style={{ minWidth: 0 }}>
            <IconCreditCardPay size={15} />
            <Text size="xs" fw={600} truncate>
              POS-термінал
            </Text>
            {isAlreadyApproved ? (
              <TableChip dot tone="success" value="Оплачено" />
            ) : activeTerminal?.autoSendOnCard ? (
              <TableChip dot tone="neutral" value="Авто" />
            ) : null}
          </Group>
          <Group gap={4} wrap="nowrap">
            {enabledTerminals.length > 1 ? (
              <Select
                size="xs"
                w={165}
                allowDeselect={false}
                disabled={charging || disabled}
                value={activeTerminal?.id ?? null}
                data={enabledTerminals.map((t) => ({ value: t.id, label: t.label }))}
                onChange={(val) => setManualTerminalId(val)}
              />
            ) : (
              <Text size="xs" c="dimmed" truncate>
                {activeTerminal?.label} ({activeTerminal?.host})
              </Text>
            )}
            <Tooltip label="Налаштування терміналів">
              <ActionIcon
                component={Link}
                to="/settings/payments?section=terminals"
                size="sm"
                variant="subtle"
                color="gray"
                aria-label="Конфігуратор терміналів"
              >
                <IconSettings size={14} />
              </ActionIcon>
            </Tooltip>
          </Group>
        </Group>

        {isAlreadyApproved && approved ? (
          <Group gap={6} align="center">
            <IconCheck size={14} color="var(--mantine-color-teal-7)" />
            <Text size="xs" c="teal.8" fw={600}>
              {formatTerminalReceiptSummary(approved.receipt)}
            </Text>
          </Group>
        ) : charging ? (
          <Group justify="space-between" align="center" gap="xs">
            <Text size="xs" fw={600} c="blue.8">
              Очікуємо оплату {uahFormat.format(normalizedAmount)} ₴ на «{activeTerminal?.label}»… Прикладіть картку
            </Text>
            <Button
              size="compact-xs"
              color="red"
              variant="light"
              leftSection={<IconX size={12} />}
              onClick={handleAbort}
            >
              Скасувати
            </Button>
          </Group>
        ) : (
          <Group justify="space-between" align="center" gap="xs">
            <Button
              size="compact-xs"
              variant="light"
              color="teal"
              leftSection={<IconCreditCardPay size={14} />}
              disabled={disabled || !activeTerminal || normalizedAmount <= 0}
              onClick={() => void handleCharge(normalizedAmount)}
            >
              Надіслати {uahFormat.format(normalizedAmount)} ₴ на термінал
            </Button>
            {activeTerminal?.autoSendOnCard ? (
              <Text size="xs" c="dimmed">
                або авто при «Провести»
              </Text>
            ) : null}
          </Group>
        )}

        {errorText ? (
          <Alert color="red" variant="light" p={6}>
            <Stack gap={6}>
              <Text size="xs">{errorText}</Text>
              {onManualCheckout ? (
                <div>
                  <Button size="compact-xs" variant="white" color="red" disabled={disabled || charging} onClick={onManualCheckout}>
                    Провести без термінала (оплачено вручну)
                  </Button>
                </div>
              ) : null}
            </Stack>
          </Alert>
        ) : null}
      </Stack>
    </div>
  )
})
