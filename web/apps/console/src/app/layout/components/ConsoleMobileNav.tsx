import { Drawer } from '@mantine/core'
import { ConsoleBrand } from './ConsoleBrand'
import { ConsoleSectionNav } from './ConsoleSectionNav'

export function ConsoleMobileNav({ opened, onClose, brandTo }: { opened: boolean; onClose: () => void; brandTo?: string | null }) {
  return (
    <Drawer
      opened={opened}
      onClose={onClose}
      position="left"
      size={300}
      title={<ConsoleBrand to={brandTo} onClick={onClose} />}
      closeButtonProps={{ 'aria-label': 'Закрити меню', size: 44 }}
      classNames={{ content: 'console-mobile-nav', body: 'console-mobile-nav-body' }}
    >
      <ConsoleSectionNav onNavigate={onClose} inlineAdmin />
    </Drawer>
  )
}
