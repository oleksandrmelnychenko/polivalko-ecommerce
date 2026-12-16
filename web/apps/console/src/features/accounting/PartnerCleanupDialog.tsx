import { Alert, Button, Group, Modal, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import type { components } from '@polivalko/shared/api/schema'
import { invalidateApiCache } from '@/shared/api/useApiQuery'
import { problemMessage } from '@/shared/api/problem'
import { notifySuccess } from '@/shared/ui/notify'
import { save, type Partner } from './api'
import { PARTNER_NAMES_CHANGED } from './PartnerNames'

type Action = 'remove' | 'archive' | 'restore'
type Result = components['schemas']['PartnerCleanupResult']
export type CleanupSelection = { cards: Partner[]; action: Action }

export function PartnerCleanupDialog({ selection, close, saved }: {
  selection: CleanupSelection
  close: () => void
  saved: () => void
}) {
  const { cards, action } = selection
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const label = action === 'restore' ? 'Відновити' : action === 'archive' ? 'Архівувати' : 'Видалити'
  async function submit() {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save<Result>('partners/cleanup', { ids: cards.map(c => c.id), action })
      if (!result.data) {
        setError(problemMessage(result.error, 'Не вдалося обробити картки. Оновіть список і спробуйте ще раз.'))
        return
      }
      const { deleted, archived, restored, skipped } = result.data
      const summary = [
        deleted && 'Видалено ' + deleted,
        archived && 'В архіві ' + archived,
        restored && 'Відновлено ' + restored,
        skipped && 'Пропущено ' + skipped + ' (захищені або вже змінені картки)',
      ].filter(Boolean).join(' · ')
      invalidateApiCache('partner-directory')
      invalidateApiCache('accounting:partners')
      window.dispatchEvent(new Event(PARTNER_NAMES_CHANGED))
      notifySuccess(summary, 'Обробку завершено')
      saved()
    } catch {
      setError('Не вдалося підтвердити результат. Оновіть список перед повторною спробою.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal opened onClose={() => { if (!busy) close() }} title={label + ' картки (' + cards.length + ')?'}
      centered size="sm" closeOnClickOutside={!busy} closeOnEscape={!busy} withCloseButton={!busy}>
      <Stack gap="sm">
        <div style={{ maxHeight: '26dvh', overflowY: 'auto', overflowWrap: 'anywhere' }}>
          {cards.map(card => <Text key={card.id} size="sm" fw={600}>{card.title} · {card.sourceId}</Text>)}
        </div>
        {action === 'remove' ? (
          <Alert color="orange">
            Картки без зв’язків буде видалено назавжди. Навколо не імпортує їх повторно.
            Картки з документами, договорами, боргами або іншими зв’язками перейдуть в архів.
          </Alert>
        ) : (
          <Text size="sm">{action === 'restore'
            ? 'Картки повернуться до активного списку та пошуку.'
            : 'Картки зникнуть з активного списку. Історія збережеться, картки можна буде відновити.'}</Text>
        )}
        {error && <Alert color="red">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={close} disabled={busy} data-autofocus>Скасувати</Button>
          <Button color={action === 'remove' ? 'red' : undefined} loading={busy} onClick={submit}>{label}</Button>
        </Group>
      </Stack>
    </Modal>
  )
}
