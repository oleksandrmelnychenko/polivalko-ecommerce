import { Kbd, Tooltip, UnstyledButton } from '@mantine/core'
import { IconSearch } from '@tabler/icons-react'
import { openSearchPalette } from '@/shared/lib/events'

export function SearchButton() {
  return (
    <Tooltip label="Пошук (Ctrl+K)" openDelay={350} position="bottom">
      <UnstyledButton className="console-search-button" onClick={openSearchPalette} aria-label="Пошук" aria-keyshortcuts="Control+K Meta+K">
        <IconSearch size={16} stroke={1.8} aria-hidden="true" />
        <span className="console-search-button-label">Пошук</span>
        <Kbd size="xs" className="console-search-button-kbd">
          Ctrl K
        </Kbd>
      </UnstyledButton>
    </Tooltip>
  )
}
