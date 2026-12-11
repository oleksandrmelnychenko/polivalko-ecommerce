import { CloseButton, TextInput } from '@mantine/core'
import { IconSearch } from '@tabler/icons-react'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'

type ListSearchProps = {
  value: string
  placeholder: string
  onChange: (value: string) => void
  hideLabel?: boolean
}

export function ListSearch({ value, placeholder, onChange, hideLabel = false }: ListSearchProps) {
  const { text, changeText, clear, flush } = useDebouncedSearch(value, onChange, 250)

  return (
    <TextInput
      className="app-filter-wide"
      label={hideLabel ? undefined : 'Пошук'}
      aria-label={hideLabel ? 'Пошук' : undefined}
      placeholder={placeholder}
      value={text}
      leftSection={<IconSearch size={16} stroke={1.7} />}
      rightSection={text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={clear} /> : null}
      autoComplete="off"
      spellCheck={false}
      onChange={(event) => changeText(event.currentTarget.value)}
      onKeyDown={(event) => {
        if (event.key === 'Enter') flush()
      }}
    />
  )
}
