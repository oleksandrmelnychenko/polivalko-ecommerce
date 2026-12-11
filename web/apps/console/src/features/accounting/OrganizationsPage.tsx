import { Alert, Button, Group, Select, Stack, Text, TextInput } from '@mantine/core'
import { IconBuilding, IconDeviceFloppy, IconPlus } from '@tabler/icons-react'
import { useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { LeaveGuard } from '@/shared/ui/LeaveGuard'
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

  const orgs = [...(query.data ?? [])].sort((a, b) => a.title.localeCompare(b.title, 'uk'))
  const selected = orgs.find((o) => o.orgId === params.get('org')) ?? orgs[0]

  return (
    <Stack className="ledger-workspace" gap="sm">
      <PageHeader
        title="Організації (ФОП)"
        actions={
          orgs.length > 0 || canManageReferences ? (
            <Group gap={6} wrap="nowrap">
              {orgs.length > 0 && (
                <Select
                  className="org-header-select"
                  size="xs"
                  radius="xl"
                  aria-label="Організація (ФОП)"
                  searchable
                  filter={smartOptionsFilter}
                  allowDeselect={false}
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
              )}
              {canManageReferences && (
                <Button
                  radius="xl"
                  variant="default"
                  leftSection={<IconPlus size={16} />}
                  onClick={() => setRefsOpen(true)}
                >
                  Додати ФОП / склад
                </Button>
              )}
            </Group>
          ) : undefined
        }
      />

      {query.status !== 'ready' ? (
        <PageState kind={query.status} onRetry={query.reload} />
      ) : orgs.length === 0 ? (
        <Alert color="gray" variant="light">
          {canManageReferences
            ? 'Організацій (ФОП) ще не додано. Натисніть «Додати ФОП / склад», щоб створити першу.'
            : 'Організацій (ФОП) ще не додано.'}
        </Alert>
      ) : selected ? (
        <OrganizationRequisitesForm
          key={selected.orgId}
          org={selected}
          editable={editable}
          onSaved={() => query.reload()}
        />
      ) : null}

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

  function resetForm() {
    setFullName(org.fullName ?? org.title)
    setTaxId(org.taxId ?? '')
    setIban(org.iban ?? '')
    setBankName(org.bankName ?? '')
    setAddress(org.address ?? '')
    setPhone(org.phone ?? '')
    setEmail(org.email ?? '')
    setSignatory(org.signatory ?? '')
    setVatNote(org.vatNote ?? 'Без ПДВ')
    setError('')
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!editable || busy) return
    const cleanTaxId = taxId.replace(/\s+/g, '')
    const cleanIban = iban.replace(/\s+/g, '').toUpperCase()
    const cleanEmail = email.trim()
    if (cleanTaxId && !/^\d{8}$|^\d{10}$/.test(cleanTaxId)) {
      setError('РНОКПП має містити 10 цифр, код ЄДРПОУ — 8 цифр.')
      return
    }
    if (cleanIban && !/^UA\d{27}$/.test(cleanIban)) {
      setError('IBAN має починатися з UA і містити 29 символів (UA та 27 цифр).')
      return
    }
    if (cleanEmail && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(cleanEmail)) {
      setError('Вкажіть коректну адресу електронної пошти.')
      return
    }
    setBusy(true)
    setError('')
    try {
      const result = await save<OrganizationRequisitesRow>(
        'organizations/' + encodeURIComponent(org.orgId) + '/requisites',
        {
          fullName: fullName.trim() || null,
          taxId: cleanTaxId || null,
          iban: cleanIban || null,
          bankName: bankName.trim() || null,
          address: address.trim() || null,
          phone: phone.trim() || null,
          email: cleanEmail || null,
          signatory: signatory.trim() || null,
          vatNote: vatNote.trim() || null,
        },
        'PUT',
      )
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося зберегти реквізити ФОПа.'))
        return
      }
      if (result.data) {
        setFullName(result.data.fullName ?? org.title)
        setTaxId(result.data.taxId ?? '')
        setIban(result.data.iban ?? '')
        setBankName(result.data.bankName ?? '')
        setAddress(result.data.address ?? '')
        setPhone(result.data.phone ?? '')
        setEmail(result.data.email ?? '')
        setSignatory(result.data.signatory ?? '')
        setVatNote(result.data.vatNote ?? 'Без ПДВ')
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
      <LeaveGuard when={dirty} />
      <header className="ledger-card-head">
        <h2>
          <span style={{ display: 'inline-flex', alignItems: 'center', gap: 8 }}>
            <IconBuilding size={18} aria-hidden="true" />
            Реквізити для документів · {org.title}
          </span>
        </h2>
        <TableChip
          dot
          tone={org.taxId && org.iban ? 'success' : 'warning'}
          value={org.taxId && org.iban ? 'Реквізити заповнено' : 'Заповніть ЄДРПОУ та IBAN для друку'}
        />
      </header>
      <div style={{ padding: '4px var(--app-card-inset-inline) var(--app-card-inset-inline)' }}>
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
              label="Код ЄДРПОУ / РНОКПП"
              placeholder="8 цифр ЄДРПОУ або 10 цифр РНОКПП"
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
              label="Електронна пошта"
              type="email"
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
              {dirty && (
                <Button variant="default" disabled={busy} onClick={resetForm}>
                  Скасувати зміни
                </Button>
              )}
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
      </div>
    </section>
  )
}
