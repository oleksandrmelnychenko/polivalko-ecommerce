import { ActionIcon, Group, Menu, NumberInput, Text, Tooltip } from '@mantine/core'
import { IconCheck, IconChevronDown, IconChevronLeft, IconChevronRight, IconRefresh } from '@tabler/icons-react'
import { useRef, useState } from 'react'
import { PAGE_SIZE_OPTIONS } from './pageSize'
import './paginator.css'

export type PaginatorProps = {
  page: number
  pageSize: number
  totalPages?: number
  hasNext?: boolean
  pageSizeOptions?: readonly number[]
  isLoading?: boolean
  className?: string
  onPageChange: (page: number) => void
  onPageSizeChange?: (pageSize: number) => void
  onRefresh?: () => void
}

const SCROLLABLE_TABLE_SELECTOR = '.data-table-scroll, .register-scroll, .prices-table-wrap, .activity-table-wrap, .dash-compact-table-wrap, .pa-table-scroll, .rep-table-scroll, .organic-table-wrap'

function scrollNearestToTop(node: HTMLElement | null) {
  if (!node) return
  const container = node.closest('.data-table, .ledger-card, .sales-register, .prices-register, .pa-card, .ba-card, .console-list-page, .console-frame, main')
  if (container) {
    container.querySelectorAll<HTMLElement>(SCROLLABLE_TABLE_SELECTOR).forEach((el) => {
      if (el.scrollTop > 0) el.scrollTop = 0
    })
  }
  let current: HTMLElement | null = node.parentElement
  while (current) {
    if (current.scrollTop > 0) current.scrollTop = 0
    current = current.parentElement
  }
  if (typeof window !== 'undefined' && window.scrollY > 0) {
    window.scrollTo({ top: 0 })
  }
}

export function Paginator({
  page,
  pageSize,
  totalPages,
  hasNext,
  pageSizeOptions = PAGE_SIZE_OPTIONS,
  isLoading = false,
  className,
  onPageChange,
  onPageSizeChange,
  onRefresh,
}: PaginatorProps) {
  const rootRef = useRef<HTMLDivElement | null>(null)
  const canPrevious = page > 1
  const canNext = hasNext ?? (typeof totalPages === 'number' ? page < totalPages : true)
  const [draft, setDraft] = useState(() => ({ page, value: String(page) }))
  const currentDraft = draft.page === page ? draft.value : String(page)

  function goToPage(nextPage: number) {
    if (nextPage === page) return
    scrollNearestToTop(rootRef.current)
    onPageChange(nextPage)
  }

  function commitDraft() {
    const parsed = Math.floor(Number(currentDraft))
    if (!Number.isFinite(parsed) || parsed < 1) {
      setDraft({ page, value: String(page) })
      return
    }
    const clamped = typeof totalPages === 'number' ? Math.min(parsed, Math.max(1, totalPages)) : parsed
    if (clamped !== page) goToPage(clamped)
    setDraft({ page: clamped, value: String(clamped) })
  }

  return (
    <Group ref={rootRef} className={['app-paginator', className].filter(Boolean).join(' ')} gap={2} wrap="nowrap" role="navigation" aria-label="Сторінки">
      {onPageSizeChange ? (
        <>
          <Menu position="bottom-start" offset={6} width={180} withinPortal shadow="md" radius="md">
            <Menu.Target>
              <button type="button" className="app-paginator-size" disabled={isLoading} aria-label={`Рядків на сторінці: ${pageSize}`}>
                <span className="app-paginator-size-value">{pageSize}</span>
                <span>рядків</span>
                <IconChevronDown className="app-paginator-size-chevron" size={14} stroke={1.8} aria-hidden="true" />
              </button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Label>Рядків на сторінці</Menu.Label>
              {pageSizeOptions.map((size) => (
                <Menu.Item
                  key={size}
                  className="app-paginator-size-option"
                  data-active={size === pageSize || undefined}
                  rightSection={size === pageSize ? <IconCheck size={15} stroke={2} /> : null}
                  onClick={() => {
                    if (size !== pageSize) onPageSizeChange(size)
                  }}
                >
                  {size}
                </Menu.Item>
              ))}
            </Menu.Dropdown>
          </Menu>
          <span className="app-paginator-divider" aria-hidden="true" />
        </>
      ) : null}
      <Text className="app-paginator-label" size="xs">
        стор.
      </Text>
      <NumberInput
        allowDecimal={false}
        allowNegative={false}
        aria-label="Номер сторінки"
        disabled={isLoading}
        hideControls
        min={1}
        max={typeof totalPages === 'number' ? Math.max(1, totalPages) : undefined}
        size="xs"
        value={currentDraft}
        w={56}
        onBlur={commitDraft}
        onChange={(value) => setDraft({ page, value: String(value) })}
        onKeyDown={(event) => {
          if (event.key === 'Enter') event.currentTarget.blur()
        }}
      />
      {typeof totalPages === 'number' ? (
        <Text className="app-paginator-label" size="xs">
          / {Math.max(1, totalPages)}
        </Text>
      ) : null}
      <ActionIcon aria-label="Попередня сторінка" color="gray" disabled={!canPrevious || isLoading} size="sm" variant="subtle" onClick={() => goToPage(Math.max(1, page - 1))}>
        <IconChevronLeft size={16} />
      </ActionIcon>
      <ActionIcon aria-label="Наступна сторінка" color="gray" disabled={!canNext || isLoading} size="sm" variant="subtle" onClick={() => goToPage(page + 1)}>
        <IconChevronRight size={16} />
      </ActionIcon>
      {onRefresh ? (
        <Tooltip label="Оновити">
          <ActionIcon aria-label="Оновити" color="gray" loading={isLoading} size="sm" variant="subtle" onClick={onRefresh}>
            <IconRefresh size={16} />
          </ActionIcon>
        </Tooltip>
      ) : null}
    </Group>
  )
}
