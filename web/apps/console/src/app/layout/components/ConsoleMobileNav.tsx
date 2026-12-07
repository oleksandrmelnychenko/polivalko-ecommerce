import { Drawer } from '@mantine/core'
import { ConsoleBrand } from './ConsoleBrand'
import { ConsoleSectionNav } from './ConsoleSectionNav'

export function ConsoleMobileNav({ opened, onClose }: { opened: boolean; onClose: () => void }) {
  return (
    <Drawer
      opened={opened}
      onClose={onClose}
      position="left"
      size={300}
      title={<ConsoleBrand onClick={onClose} />}
      closeButtonProps={{ 'aria-label': 'Закрити меню' }}
      classNames={{ content: 'console-mobile-nav', body: 'console-mobile-nav-body' }}
    >
      <ConsoleSectionNav onNavigate={onClose} />
    </Drawer>
  )
}
