import { Button, CloseButton, Kbd, Modal } from '@mantine/core'
import { IconSearch } from '@tabler/icons-react'
import { useEffect, useEffectEvent, useRef, useState } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { useNavigation } from '@/features/navigation'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { onConsoleEvent } from '@/shared/lib/events'
import { interceptLeave } from '@/shared/lib/useLeaveGuard'
import { DOCUMENTS_PATH, PARTNERS_PATH } from '@/shared/ui/DocumentLink'
import { searchConsole } from '../api/searchApi'
import { MIN_TERM_LENGTH, paletteGroups, type PaletteItem, type SearchResult } from '../lib/paletteItems'
import './search.css'

function isOverlayHref(href: string): boolean {
  return href.startsWith(`${DOCUMENTS_PATH}/`) || href.startsWith(`${PARTNERS_PATH}/`)
}

export function SearchPalette() {
  const navigate = useNavigate()
  const location = useLocation()
  const { can } = usePermissions()
  const { sections, activeItem } = useNavigation()
  const [opened, setOpened] = useState(false)
  const [q, setQ] = useState('')
  const [result, setResult] = useState<{ q: string; data: SearchResult | null } | null>(null)
  const [active, setActive] = useState(0)
  const [attempt, setAttempt] = useState(0)
  const inputRef = useRef<HTMLInputElement>(null)
  const lastPointerRef = useRef<{ x: number; y: number } | null>(null)
  const ignorePointerUntilMoveRef = useRef(false)

  const open = useEffectEvent(() => {
    if (opened) return
    setQ('')
    setResult(null)
    setActive(0)
    lastPointerRef.current = null
    ignorePointerUntilMoveRef.current = false
    setOpened(true)
  })

  const handleGlobalKey = useEffectEvent((event: KeyboardEvent) => {
    const isCommandK = (event.ctrlKey || event.metaKey) && (event.code === 'KeyK' || event.key.toLowerCase() === 'k')
    if (isCommandK) {
      event.preventDefault()
      if (opened) {
        setOpened(false)
      } else {
        open()
      }
      return
    }
    const target = event.target
    const typing = target instanceof HTMLElement && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))
    const onPos = location.pathname === '/sales/pos' || location.pathname.startsWith('/sales/pos/')
    const hasModifier = event.ctrlKey || event.metaKey || event.altKey
    const dialogOpen = Boolean(document.querySelector('[role="dialog"]'))
    if (event.key === '/' && !hasModifier && !typing && !onPos && !opened && !dialogOpen) {
      event.preventDefault()
      open()
    }
  })

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => handleGlobalKey(event)
    window.addEventListener('keydown', onKey)
    const off = onConsoleEvent('open-search', () => open())
    return () => {
      window.removeEventListener('keydown', onKey)
      off()
    }
  }, [])

  const term = q.trim()

  useEffect(() => {
    if (!opened || term.length < MIN_TERM_LENGTH) return undefined
    const controller = new AbortController()
    const timer = window.setTimeout(() => {
      searchConsole(term, controller.signal)
        .then(({ data }) => {
          if (controller.signal.aborted) return
          setResult({ q: term, data: data ?? null })
          setActive(0)
        })
        .catch(() => {
          if (!controller.signal.aborted) setResult({ q: term, data: null })
        })
    }, 180)
    return () => {
      controller.abort()
      window.clearTimeout(timer)
    }
  }, [opened, term, attempt])

  const current = result && result.q === term ? result.data : null
  const groups = paletteGroups(term, sections, current, {
    canViewCustomers: can(PermissionKeys.Customers.View),
    canViewOrders: can(PermissionKeys.Orders.View),
    activeNavId: activeItem?.id ?? null,
    currentPathname: location.pathname,
  })
  const items = groups.flatMap((group) => group.items)
  const clampedActive = items.length > 0 ? Math.min(active, items.length - 1) : 0
  const searching = term.length >= MIN_TERM_LENGTH && result?.q !== term
  const failed = term.length >= MIN_TERM_LENGTH && result?.q === term && result.data === null
  const needsMoreChars = term.length > 0 && term.length < MIN_TERM_LENGTH && groups.length === 0
  const offsets = groups.map((_, index) => groups.slice(0, index).reduce((sum, group) => sum + group.items.length, 0))

  const activeItemKey = items[clampedActive]?.key
  useEffect(() => {
    if (!opened || !activeItemKey) return
    document.getElementById(`palette-${activeItemKey}`)?.scrollIntoView({ block: 'nearest' })
  }, [activeItemKey, opened])

  function go(item: PaletteItem | undefined) {
    if (!item) return
    setOpened(false)
    if (interceptLeave(item.href)) return
    if (isOverlayHref(item.href)) {
      const currentIsOverlay = isOverlayHref(location.pathname)
      const fallbackBackground = location.pathname.startsWith(`${PARTNERS_PATH}/`) ? PARTNERS_PATH : DOCUMENTS_PATH
      const documentBackground = currentIsOverlay
        ? ((location.state as { documentBackground?: unknown } | null)?.documentBackground ?? fallbackBackground)
        : location
      navigate(item.href, { state: { documentBackground } })
      return
    }
    navigate(item.href)
  }

  return (
    <Modal
      opened={opened}
      onClose={() => setOpened(false)}
      withCloseButton={false}
      size={640}
      padding={0}
      radius={14}
      yOffset="10vh"
      classNames={{ content: 'palette', body: 'palette-body-root' }}
      aria-label="Пошук по консолі"
    >
      <div className="palette-bar">
        <IconSearch size={18} stroke={1.8} aria-hidden="true" />
        <input
          ref={inputRef}
          value={q}
          onChange={(event) => {
            setQ(event.target.value)
            setActive(0)
          }}
          onKeyDown={(event) => {
            if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
              event.preventDefault()
              if (items.length) {
                ignorePointerUntilMoveRef.current = true
                setActive((index) => (index + (event.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length)
              }
            } else if ((event.key === 'Home' || event.key === 'End') && !event.shiftKey && items.length) {
              event.preventDefault()
              ignorePointerUntilMoveRef.current = true
              setActive(event.key === 'Home' ? 0 : items.length - 1)
            } else if (event.key === 'Enter') {
              event.preventDefault()
              go(items[clampedActive])
            }
          }}
          placeholder="Замовлення, телефон, покупець, товар, категорія, контрагент, розділ…"
          aria-label="Що шукаємо"
          role="combobox"
          aria-expanded={items.length > 0}
          aria-controls={groups.length > 0 ? 'palette-list' : undefined}
          aria-activedescendant={items[clampedActive] ? `palette-${items[clampedActive].key}` : undefined}
          autoComplete="off"
          spellCheck={false}
          data-autofocus
        />
        {q ? (
          <CloseButton
            size="sm"
            aria-label="Очистити пошук"
            onClick={() => {
              setQ('')
              setResult(null)
              setActive(0)
              inputRef.current?.focus()
            }}
          />
        ) : null}
        <Kbd size="xs">Esc</Kbd>
      </div>
      {groups.length > 0 ? (
        <div className="palette-list" id="palette-list" role="listbox" aria-label="Результати">
          {groups.map((group, groupIndex) => (
            <div key={group.title} className="palette-group" role="group" aria-label={group.title}>
              <p className="palette-group-title" aria-hidden="true">
                {group.title}
              </p>
              {group.items.map((item, itemIndex) => {
                const index = offsets[groupIndex] + itemIndex
                const ItemIcon = item.icon
                return (
                  <div
                    key={item.key}
                    id={`palette-${item.key}`}
                    className="palette-item"
                    role="option"
                    aria-selected={index === clampedActive}
                    onPointerMove={(event) => {
                      const prev = lastPointerRef.current
                      const moved = prev !== null && (prev.x !== event.clientX || prev.y !== event.clientY)
                      lastPointerRef.current = { x: event.clientX, y: event.clientY }
                      if (ignorePointerUntilMoveRef.current) {
                        if (!moved) return
                        ignorePointerUntilMoveRef.current = false
                      } else if (!moved && prev !== null) {
                        return
                      }
                      setActive(index)
                    }}
                    onClick={() => go(item)}
                  >
                    {item.image ? (
                      <img src={item.image} alt="" className="palette-thumb" loading="lazy" />
                    ) : (
                      <span className="palette-icon">
                        <ItemIcon size={16} stroke={1.7} />
                      </span>
                    )}
                    <span className="palette-main">
                      <strong>{item.title}</strong>
                      <span>{item.sub}</span>
                    </span>
                    {item.side ? (
                      <span className={`palette-side${item.sideIsMoney ? ' money' : ''}`}>{item.side}</span>
                    ) : item.current ? (
                      <span className="palette-side palette-current">Зараз тут</span>
                    ) : null}
                  </div>
                )
              })}
            </div>
          ))}
        </div>
      ) : null}
      {needsMoreChars ? <p className="palette-empty">Введіть ще 1 символ для пошуку по замовленнях, товарах і контрагентах.</p> : null}
      {searching ? <p className="palette-empty">Шукаємо…</p> : null}
      {failed ? (
        <div className="palette-empty" role="alert">
          Не вдалося завантажити результати пошуку.{' '}
          <Button size="compact-sm" variant="subtle" onClick={() => {
            setResult(null)
            setAttempt(value => value + 1)
          }}>Повторити</Button>
        </div>
      ) : null}
      {term.length >= MIN_TERM_LENGTH && !searching && !failed && items.length === 0 ? <p className="palette-empty">Нічого не знайдено за «{term}».</p> : null}
      <div className="palette-foot" aria-hidden="true">
        <span>
          <Kbd size="xs">↑</Kbd> <Kbd size="xs">↓</Kbd> вибрати
        </span>
        <span>
          <Kbd size="xs">Enter</Kbd> відкрити
        </span>
        <span>
          <Kbd size="xs">Ctrl K</Kbd> або <Kbd size="xs">/</Kbd> з будь-якої сторінки
        </span>
      </div>
    </Modal>
  )
}
