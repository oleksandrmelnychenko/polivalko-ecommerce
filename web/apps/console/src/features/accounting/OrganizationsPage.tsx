import { Alert, Button, Group, Select, Stack, Text, TextInput } from '@mantine/core'
import { IconBuilding, IconDeviceFloppy, IconPlus } from '@tabler/icons-react'
import { useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { TableChip } from '@/shared/ui/TableChip'
import { notifySuccess } from '@/shared/ui/notify'
import { ReferencesModal } from './ReferencesModal'
import { save, useRegister } from './api'

export type OrganizationRequisitesRow = {
  orgId: string
  title: string
  fullName: string | null
  taxId: string | null
  iban: string | null
  bankName: string | null
  address: string | null
  phone: string | null
  email: string | null
  signatory: string | null
  vatNote: string | null
}

export function OrganizationsPage() {
  const { can } = usePermissions()
  const editable = can(PermissionKeys.Accounting.ManageOrganizations)
  const canManageReferences = editable && can(PermissionKeys.Accounting.Edit)
  const query = useRegister<OrganizationRequisitesRow[]>('organizations/requisites')
  const [params, setParams] = useSearchParams()
  const [refsOpen, setRefsOpen] = useState(false)

  const orgs = query.data ?? []
  const selected = orgs.find((o) => o.orgId === params.get('org')) ?? orgs[0]

  return (
    <Stack className="ledger-workspace" gap="md">
      <PageHeader
        title="Організації (ФОП)"
        actions={
          canManageReferences ? (
            <Button
              radius="xl"
              variant="default"
              leftSection={<IconPlus size={16} />}
              onClick={() => setRefsOpen(true)}
            >
              Додати ФОП / склад
            </Button>
          ) : undefined
        }
      />

      {query.status !== 'ready' ? (
        <PageState kind={query.status} onRetry={query.reload} />
      ) : orgs.length === 0 ? (
        <Alert color="gray" variant="light">
          Організацій (ФОП) ще не додано. Натисніть «Додати ФОП / склад», щоб створити першу.
        </Alert>
      ) : (
        <>
          <Group align="end" gap="sm" wrap="wrap">
            <Select
              label="Організація (ФОП)"
              searchable
              allowDeselect={false}
              style={{ minWidth: 300 }}
              data={orgs.map((o) => ({
                value: o.orgId,
                label: o.taxId ? `${o.title} (${o.taxId})` : o.title,
              }))}
              value={selected?.orgId ?? null}
              onChange={(id) => {
                const next = new URLSearchParams(params)
                if (id) next.set('org', id)
                else next.delete('org')
                setParams(next, { replace: true })
              }}
            />
            {selected ? (
              <TableChip
                dot
                tone={selected.taxId && selected.iban ? 'success' : 'warning'}
                value={selected.taxId && selected.iban ? 'Реквізити заповнено' : 'Заповніть ЄДРПОУ та IBAN для друку'}
              />
            ) : null}
          </Group>

          {selected ? (
            <OrganizationRequisitesForm
              key={selected.orgId}
              org={selected}
              editable={editable}
              onSaved={() => query.reload()}
            />
          ) : null}
        </>
      )}

      {refsOpen ? (
        <ReferencesModal
          close={() => setRefsOpen(false)}
          onChanged={() => query.reload()}
        />
      ) : null}
    </Stack>
  )
}

function OrganizationRequisitesForm({
  org,
  editable,
  onSaved,
}: {
  org: OrganizationRequisitesRow
  editable: boolean
  onSaved: () => void
}) {
  const [fullName, setFullName] = useState(org.fullName ?? org.title)
  const [taxId, setTaxId] = useState(org.taxId ?? '')
  const [iban, setIban] = useState(org.iban ?? '')
  const [bankName, setBankName] = useState(org.bankName ?? '')
  const [address, setAddress] = useState(org.address ?? '')
  const [phone, setPhone] = useState(org.phone ?? '')
  const [email, setEmail] = useState(org.email ?? '')
  const [signatory, setSignatory] = useState(org.signatory ?? '')
  const [vatNote, setVatNote] = useState(org.vatNote ?? 'Без ПДВ')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const dirty =
    fullName.trim() !== (org.fullName ?? org.title).trim() ||
    taxId.trim() !== (org.taxId ?? '').trim() ||
    iban.replace(/\s+/g, '').toUpperCase() !== (org.iban ?? '').replace(/\s+/g, '').toUpperCase() ||
    bankName.trim() !== (org.bankName ?? '').trim() ||
    address.trim() !== (org.address ?? '').trim() ||
    phone.trim() !== (org.phone ?? '').trim() ||
    email.trim() !== (org.email ?? '').trim() ||
    signatory.trim() !== (org.signatory ?? '').trim() ||
    vatNote.trim() !== (org.vatNote ?? 'Без ПДВ').trim()

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!editable || busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save<OrganizationRequisitesRow>(
        'organizations/' + encodeURIComponent(org.orgId) + '/requisites',
        {
          fullName: fullName.trim() || null,
          taxId: taxId.trim() || null,
          iban: iban.trim() || null,
          bankName: bankName.trim() || null,
          address: address.trim() || null,
          phone: phone.trim() || null,
          email: email.trim() || null,
          signatory: signatory.trim() || null,
          vatNote: vatNote.trim() || null,
        },
        'PUT',
      )
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося зберегти реквізити ФОПа.'))
        return
      }
      notifySuccess(`Реквізити «${org.title}» збережено.`)
      onSaved()
    } catch {
      setError('Немає зв’язку із сервером. Спробуйте ще раз.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="ledger-card">
      <header className="ledger-card-head">
        <h2>
          <span style={{ display: 'inline-flex', alignItems: 'center', gap: 8 }}>
            <IconBuilding size={18} aria-hidden="true" />
            Реквізити для документів · {org.title}
          </span>
        </h2>
      </header>
      <Text size="sm" c="dimmed" mb="md">
        Ці дані автоматично підставляються у видаткові накладні, рахунки на оплату (з QR-кодом НБУ), прибуткові накладні та повернення.
      </Text>

      {error ? (
        <Alert color="red" variant="light" mb="md" role="alert">
          {error}
        </Alert>
      ) : null}

      <form onSubmit={submit}>
        <Stack gap="sm" maw={760}>
          <TextInput
            label="Повна назва для друку"
            placeholder="ФОП Валко Анатолій Борисович"
            maxLength={250}
            disabled={!editable || busy}
            value={fullName}
            onChange={(e) => setFullName(e.currentTarget.value)}
          />

          <Group grow align="start" gap="sm">
            <TextInput
              label="ІПН / ЄДРПОУ"
              placeholder="10 цифр ІПН або 8 цифр ЄДРПОУ"
              maxLength={30}
              disabled={!editable || busy}
              value={taxId}
              onChange={(e) => setTaxId(e.currentTarget.value)}
            />
            <TextInput
              label="Розрахунковий рахунок (IBAN)"
              placeholder="UA000000000000000000000000000"
              maxLength={40}
              disabled={!editable || busy}
              value={iban}
              onChange={(e) => setIban(e.currentTarget.value)}
            />
          </Group>

          <Group grow align="start" gap="sm">
            <TextInput
              label="Назва банку"
              placeholder="АТ «Універсал Банк» (monobank)"
              maxLength={200}
              disabled={!editable || busy}
              value={bankName}
              onChange={(e) => setBankName(e.currentTarget.value)}
            />
            <TextInput
              label="Статус ПДВ (для накладних і рахунків)"
              placeholder="Без ПДВ"
              maxLength={160}
              disabled={!editable || busy}
              value={vatNote}
              onChange={(e) => setVatNote(e.currentTarget.value)}
            />
          </Group>

          <TextInput
            label="Адреса (юридична або фактична)"
            placeholder="м. Буча, вул. Депутатська, 1-В, павільйон 8-12"
            maxLength={300}
            disabled={!editable || busy}
            value={address}
            onChange={(e) => setAddress(e.currentTarget.value)}
          />

          <Group grow align="start" gap="sm">
            <TextInput
              label="Телефон"
              placeholder="+38 (073) 818-52-22"
              maxLength={60}
              disabled={!editable || busy}
              value={phone}
              onChange={(e) => setPhone(e.currentTarget.value)}
            />
            <TextInput
              label="Email"
              placeholder="shop.polivalko@gmail.com"
              maxLength={160}
              disabled={!editable || busy}
              value={email}
              onChange={(e) => setEmail(e.currentTarget.value)}
            />
          </Group>

          <TextInput
            label="Підписант («Відпустив / Виписав»)"
            placeholder="Валко А. Б."
            maxLength={160}
            disabled={!editable || busy}
            value={signatory}
            onChange={(e) => setSignatory(e.currentTarget.value)}
          />

          {editable ? (
            <Group justify="flex-end" mt="xs">
              <Button
                type="submit"
                loading={busy}
                disabled={!dirty}
                leftSection={<IconDeviceFloppy size={16} />}
              >
                Зберегти реквізити
              </Button>
            </Group>
          ) : null}
        </Stack>
      </form>
    </section>
  )
}
