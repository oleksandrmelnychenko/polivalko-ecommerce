import { use } from 'react'
import { NavigationBadgeContext, NavigationContext } from './NavigationContext'

export function useNavigation() {
  const value = use(NavigationContext)
  if (!value) throw new Error('useNavigation must be used inside NavigationProvider')
  return value
}

export function useNavigationBadge() {
  const badgeOf = use(NavigationBadgeContext)
  if (!badgeOf) throw new Error('useNavigationBadge must be used inside NavigationProvider')
  return badgeOf
}
