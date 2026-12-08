import { SegmentedControl } from '@mantine/core'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { interceptLeave } from '@/shared/lib/useLeaveGuard'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { RedirectsPanel } from '../components/RedirectsPanel'
import { SeoTemplatesPanel } from '../components/SeoTemplatesPanel'
import './site.css'

type SeoTab = 'redirects' | 'templates'

export function SeoPage() {
  const { can } = usePermissions()
  const [params, setParams] = useSearchParams()
  const tabs: { value: SeoTab; label: string }[] = [
    ...(can(PermissionKeys.Catalog.ManageRedirects) ? [{ value: 'redirects' as const, label: 'Перенаправлення' }] : []),
    ...(can(PermissionKeys.Site.ManageSeo) ? [{ value: 'templates' as const, label: 'Мета-шаблони' }] : []),
  ]
  const requested = params.get('tab')
  const tab = tabs.find((item) => item.value === requested)?.value ?? tabs[0]?.value

  function selectTab(next: SeoTab) {
    if (next === tab) return
    const query = new URLSearchParams(params)
    query.set('tab', next)
    if (interceptLeave(`/site/seo?${query.toString()}`)) return
    setParams(query, { replace: true })
  }

  if (!tab) {
    return (
      <>
        <PageHeader title="SEO" />
        <PageState kind="forbidden" description="Потрібне право «Перенаправлення адрес (SEO)» або «SEO: мета-шаблони»." />
      </>
    )
  }

  const tabSwitch =
    tabs.length > 1 ? (
      <SegmentedControl
        className="page-mode-switch"
        size="xs"
        radius="xl"
        aria-label="Розділи SEO"
        data={tabs}
        value={tab}
        onChange={(next) => selectTab(next as SeoTab)}
      />
    ) : null

  return (
    <div className="site-seo-workspace">
      {tab === 'redirects' ? <RedirectsPanel headerPrefix={tabSwitch} /> : <SeoTemplatesPanel headerPrefix={tabSwitch} />}
    </div>
  )
}
