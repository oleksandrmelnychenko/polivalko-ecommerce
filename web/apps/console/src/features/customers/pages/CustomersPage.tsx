import { SegmentedControl } from '@mantine/core'
import { useSearchParams } from 'react-router-dom'
import type { AccountListItem } from '@/shared/sales/salesLookups'
import { ListPage } from '@/shared/ui/ListPage'
import { PageHeader } from '@/shared/ui/PageHeader'
import { AccountsTab } from '../components/AccountsTab'
import { OrderCustomersTab } from '../components/OrderCustomersTab'
import '@/shared/ui/split/split.css'
import '@/shared/sales/sales-list.css'
import './customers.css'

type CustomersTab = 'orders' | 'accounts'

const TABS: { value: CustomersTab; label: string }[] = [
  { value: 'orders', label: 'За замовленнями' },
  { value: 'accounts', label: 'Кабінети' },
]

export function CustomersPage() {
  const [params, setParams] = useSearchParams()
  const tab: CustomersTab = params.get('tab') === 'accounts' ? 'accounts' : 'orders'

  function changeTab(next: CustomersTab, id?: string) {
    if (next === tab && !id) return
    const pageSize = params.get('pageSize')
    const search = new URLSearchParams()
    if (next === 'accounts') search.set('tab', 'accounts')
    if (pageSize) search.set('pageSize', pageSize)
    if (id) search.set('id', id)
    setParams(search, { replace: !id })
  }

  return (
    <ListPage className="sales-list-page customers-list-page">
      <PageHeader
        title="Покупці"
        actions={
          <SegmentedControl
            className="page-mode-switch"
            size="xs"
            radius="xl"
            aria-label="Режим покупців"
            data={TABS}
            value={tab}
            onChange={(next) => changeTab(next as CustomersTab)}
          />
        }
      />
      {tab === 'accounts' ? <AccountsTab /> : <OrderCustomersTab onOpenAccount={(account: AccountListItem) => changeTab('accounts', account.id)} />}
    </ListPage>
  )
}
