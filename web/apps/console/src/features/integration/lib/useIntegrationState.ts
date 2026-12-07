import { useCallback, useMemo } from 'react'
import { useSearchParams } from 'react-router-dom'
import { NOVA_POSHTA_JOB } from './labels'

export const INTEGRATION_TABS = ['jobs', 'runs', 'outbox'] as const

export type IntegrationTab = (typeof INTEGRATION_TABS)[number]

export function useIntegrationState(canManageOutbox: boolean) {
  const [params, setParams] = useSearchParams()
  const raw = params.get('tab')

  const tab = useMemo<IntegrationTab>(() => {
    if (!raw || !INTEGRATION_TABS.includes(raw as IntegrationTab)) return 'jobs'
    if (raw === 'outbox' && !canManageOutbox) return 'jobs'
    return raw as IntegrationTab
  }, [raw, canManageOutbox])

  const selectedJob =
    params.get('selectedJob') ??
    (tab === 'jobs' ? params.get('job') : null) ??
    (raw === 'novaposhta' ? NOVA_POSHTA_JOB : '')

  const runJob =
    params.get('runJob') ??
    (tab === 'runs' ? params.get('job') : null) ??
    ''

  const update = useCallback(
    (next: { tab?: IntegrationTab; selectedJob?: string | null; runJob?: string | null }) => {
      setParams(
        (current) => {
          const search = new URLSearchParams(current)
          search.delete('job')
          if (next.tab) {
            if (next.tab === 'jobs') search.delete('tab')
            else search.set('tab', next.tab)
          }
          if (next.selectedJob !== undefined) {
            if (next.selectedJob) search.set('selectedJob', next.selectedJob)
            else search.delete('selectedJob')
          }
          if (next.runJob !== undefined) {
            if (next.runJob) search.set('runJob', next.runJob)
            else search.delete('runJob')
          }
          return search
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const setTab = useCallback((next: IntegrationTab) => update({ tab: next }), [update])
  const selectJob = useCallback((next: string) => update({ tab: 'jobs', selectedJob: next }), [update])
  const setRunJob = useCallback((next: string | null) => update({ tab: 'runs', runJob: next }), [update])

  return { tab, selectedJob, runJob, setTab, selectJob, setRunJob }
}
