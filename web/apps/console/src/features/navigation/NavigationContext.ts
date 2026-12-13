import { createContext } from 'react'
import type { NavItem, NavSection } from './lib/navigationModel'

export type NavigationContextValue = {
  sections: NavSection[]
  activeSection: NavSection | null
  activeItem: NavItem | null
  activeSectionItems: NavItem[]
  firstAllowedPath: string | null
}

export const NavigationContext = createContext<NavigationContextValue | null>(null)

export const NavigationBadgeContext = createContext<((item: NavItem) => number) | null>(null)
