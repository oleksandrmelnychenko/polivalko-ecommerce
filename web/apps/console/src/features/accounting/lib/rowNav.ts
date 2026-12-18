import type { MouseEvent } from 'react'
import { matchPath, useLocation, useNavigate, type Location } from 'react-router-dom'
import { DOCUMENTS_PATH, PARTNERS_PATH, partnerPath } from '@/shared/ui/DocumentLink'

const INTERACTIVE_SELECTOR = 'a, button, input, select, textarea, [role="button"], [role="checkbox"]'

export function isInteractiveClick(e: MouseEvent<HTMLElement>): boolean {
  return Boolean((e.target as HTMLElement | null)?.closest(INTERACTIVE_SELECTOR))
}

function registerBackground(location: Location) {
  for (const path of [DOCUMENTS_PATH, PARTNERS_PATH]) {
    if (matchPath(path + '/:id', location.pathname)) {
      return (location.state as { documentBackground?: unknown } | null)?.documentBackground ?? path
    }
  }
  return location
}

export function useRowNavigate() {
  const navigate = useNavigate()
  const location = useLocation()

  return {
    openDocument(id: string) {
      const withinDocument = Boolean(matchPath(DOCUMENTS_PATH + '/:id', location.pathname))
      navigate(DOCUMENTS_PATH + '/' + encodeURIComponent(id), {
        replace: withinDocument,
        state: {
          documentBackground: withinDocument
            ? (location.state as { documentBackground?: unknown } | null)?.documentBackground
            : registerBackground(location),
        },
      })
    },
    openPartner(id: string, section?: 'balances') {
      navigate(partnerPath(id, section), {
        state: { documentBackground: registerBackground(location) },
      })
    },
    navigate,
  }
}
