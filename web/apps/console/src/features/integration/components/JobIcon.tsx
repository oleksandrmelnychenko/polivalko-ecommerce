import {
  IconBuildingStore,
  IconClockHour4,
  IconCreditCard,
  IconCurrencyHryvnia,
  IconFileImport,
  IconMoonStars,
  IconPackages,
  IconRefresh,
  IconTruckDelivery,
} from '@tabler/icons-react'

const icons: Record<string, typeof IconRefresh> = {
  'navkolo.price-stock': IconCurrencyHryvnia,
  'navkolo.catalog': IconPackages,
  'navkolo.import': IconFileImport,
  'dntrade.nightly-stock': IconMoonStars,
  'dntrade.daytime-ops': IconRefresh,
  'novaposhta.directory': IconTruckDelivery,
  'payments.reconcile': IconCreditCard,
  'catalog.supplier-freshness': IconBuildingStore,
  'ordering.expire-unpaid': IconClockHour4,
}

export function JobIcon({ job, size }: { job: string; size: number }) {
  const Icon = icons[job] ?? IconRefresh
  return <Icon size={size} stroke={1.6} />
}
