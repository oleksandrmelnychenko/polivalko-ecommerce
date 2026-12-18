import { Alert, Button, Group, Modal, Stack, TextInput } from '@mantine/core'
import { useState, type FormEvent } from 'react'
import { formatMoney } from '@polivalko/shared/lib/format'
import { cleanPart, contactParts, validNamePart } from '@polivalko/shared/lib/orderContact'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { createWaybill, type ConsoleOrder } from '../api/orderDetailApi'

export function CreateWaybill({ order, checked }: { order: ConsoleOrder; checked: boolean }) {
  const { can } = usePermissions()
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [created, setCreated] = useState('')
  const existing = order.localWaybill || created
  if (existing) return existing === 'pending'
    ? <Alert color="orange">Запит на створення ТТН уже є. Звірте реєстр відправника.</Alert>
    : <strong>ТТН {existing}</strong>
  if (!checked || !can(PermissionKeys.Orders.ChangeStatus) || !order.allowedTransitions.includes('shipped')
      || order.hasShortage || order.navkoloShippedAt || order.navkoloCancelledAt
      || (order.codPrepayment ? order.codPrepayment.isDue : order.paymentStatus !== 'succeeded')) return null

  const recipient = contactParts(order.recipientName || order.customerName)
  const cod = order.codPrepayment?.onDelivery
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const data = new FormData(event.currentTarget)
    const field = (name: string) => String(data.get(name) ?? '').trim()
    const firstName = cleanPart(field('firstName'))
    const lastName = cleanPart(field('lastName'))
    const middleName = cleanPart(field('middleName'))
    if (!validNamePart(firstName) || !validNamePart(lastName) || (middleName && !validNamePart(middleName))) {
      setError('Перевірте прізвище, ім’я та по батькові отримувача.')
      return
    }
    setBusy(true)
    setError('')
    try {
      const result = await withCsrf(headers => createWaybill(headers, order.number, {
        confirmed: true, expectedCod: Number(cod?.value ?? 0), expectedTotal: Number(order.total.value),
        firstName, lastName, middleName: middleName || null, description: field('description'),
        weight: Number(field('weight')), length: Number(field('length')), width: Number(field('width')), height: Number(field('height')),
      }))
      if (!result.data) return setError(problemMessage(result.error, 'Перевірте реєстр Нової пошти.'))
      setCreated(result.data.number)
      setOpen(false)
    } catch {
      setError('Не отримали відповідь. Перевірте реєстр Нової пошти.')
    } finally {
      setBusy(false)
    }
  }

  return <>
    <Button size="compact-sm" variant="light" onClick={() => setOpen(true)}>Створити ТТН</Button>
    <Modal opened={open} onClose={() => !busy && setOpen(false)} title="Нова пошта · одне місце">
      <form onSubmit={submit}>
        <Stack gap="sm">
          <div>{order.settlementName} · {order.warehouseName}<br />{order.recipientPhone || order.phone}</div>
          <Group grow>
            <TextInput required label="Прізвище" name="lastName" defaultValue={recipient.lastName} maxLength={50} />
            <TextInput required label="Ім’я" name="firstName" defaultValue={recipient.firstName} maxLength={50} />
          </Group>
          <TextInput label="По батькові (за наявності)" name="middleName" defaultValue={recipient.middleName} maxLength={50} />
          <TextInput required label="Опис вмісту" name="description" maxLength={36} />
          <TextInput required label="Вага, кг" name="weight" type="number" step="0.001" min={0.001} max={30} />
          <Group grow gap="xs">
            <TextInput required label="Довжина, см" name="length" type="number" min={1} max={120} />
            <TextInput required label="Ширина, см" name="width" type="number" min={1} max={120} />
            <TextInput required label="Висота, см" name="height" type="number" min={1} max={120} />
          </Group>
          <Alert>Вартість товарів {formatMoney(order.total)}. Доставку оплачує одержувач.
            <br /><strong>Післяплата — {cod && Number(cod.value) > 0 ? formatMoney(cod) : 'без післяплати'}</strong>
          </Alert>
          {error && <Alert color="red">{error}</Alert>}
          <Button type="submit" loading={busy}>Підтвердити й створити ТТН</Button>
        </Stack>
      </form>
    </Modal>
  </>
}
