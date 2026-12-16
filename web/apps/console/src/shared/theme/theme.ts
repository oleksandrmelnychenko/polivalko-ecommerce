import { ActionIcon, Alert, Autocomplete, Badge, Button, Combobox, createTheme, Drawer, Modal, MultiSelect, Select, Tooltip, parseThemeColor, type MantineColorsTuple } from '@mantine/core'
import './chip-palette.css'
import './alerts.css'
import './buttons.css'
import './selection-controls.css'
import './table-chips.css'
import './comboboxes.css'
import './segmented-controls.css'

const brand: MantineColorsTuple = [
  '#eef7f2',
  '#dcefe4',
  '#c1e2cf',
  '#9fd1b5',
  '#7bc19a',
  '#5eb886',
  '#56b881',
  '#429969',
  '#327852',
  '#265c3f',
]

const teal: MantineColorsTuple = [
  '#eff7f5',
  '#dceee9',
  '#c1e0d8',
  '#9ecfc3',
  '#79bcac',
  '#5aa996',
  '#499684',
  '#3b7e6e',
  '#2f6659',
  '#244f45',
]

const orange: MantineColorsTuple = [
  '#faf6f0',
  '#f3eadc',
  '#e5d5be',
  '#d6be9c',
  '#c5a47a',
  '#b68d5c',
  '#a67b48',
  '#8f673a',
  '#75532e',
  '#5c4023',
]

const yellow: MantineColorsTuple = [
  '#faf7ef',
  '#f3ecdb',
  '#e6dabe',
  '#d7c49d',
  '#c6ad7c',
  '#b59760',
  '#a3844b',
  '#8a6e3d',
  '#705830',
  '#574425',
]

const red: MantineColorsTuple = [
  '#fbf4f4',
  '#f5e5e5',
  '#e9cdcd',
  '#dbb1b1',
  '#cc9191',
  '#be7373',
  '#b35c5c',
  '#9c4949',
  '#823b3b',
  '#682e2e',
]

const blue: MantineColorsTuple = [
  '#f2f5f9',
  '#e4eaf2',
  '#cdd8e6',
  '#b3c3d8',
  '#96acc7',
  '#7a95b5',
  '#6480a3',
  '#526b8c',
  '#425773',
  '#33445c',
]

const cyan: MantineColorsTuple = [
  '#f0f7f8',
  '#dfeef0',
  '#c5dfe3',
  '#a7cdd3',
  '#86b9c1',
  '#6aa4ad',
  '#559099',
  '#457a82',
  '#37636a',
  '#2b4e54',
]

const violet: MantineColorsTuple = [
  '#f5f3f9',
  '#e9e5f2',
  '#d6cfe6',
  '#c0b5d8',
  '#a799c7',
  '#9080b5',
  '#7b6aa3',
  '#66568c',
  '#534573',
  '#41365c',
]

const fontFamily = 'var(--font-sans)'

const comboboxStyles = {
  dropdown: { minWidth: 'max(220px, var(--popover-anchor-width, 0px))' },
}

const chipTones: Record<string, string> = {
  gray: 'neutral',
  dark: 'neutral',
  blue: 'document',
  cyan: 'source',
  teal: 'storage',
  green: 'success',
  brand: 'success',
  yellow: 'warning',
  orange: 'warning',
  red: 'danger',
  violet: 'product',
}

function graphiteControl({ variant, color }: { variant?: string; color?: string }) {
  const accent = color === 'brand' || color === 'teal' || color === 'green'
  const dark = color === 'dark' || color === 'black' || color === 'var(--brand-ink)'
  if (accent && variant === 'subtle') return { root: 'app-action-ink' }
  const filled = !variant || variant === 'filled'
  if ((filled && (dark || accent)) || (accent && variant === 'light')) {
    return { root: 'app-btn-graphite' }
  }
  return {}
}

export const theme = createTheme({
  fontFamily,
  fontFamilyMonospace: 'var(--font-mono)',
  headings: { fontFamily, fontWeight: '600' },
  black: '#1a1a1a',
  colors: { brand, green: brand, teal, orange, yellow, red, blue, cyan, violet },
  primaryColor: 'brand',
  primaryShade: 6,
  defaultRadius: 'md',
  cursorType: 'pointer',
  components: {
    Button: Button.extend({
      defaultProps: { color: 'dark' },
      classNames: (_theme, props) => graphiteControl({ variant: props.variant, color: props.color ?? 'dark' }),
    }),
    ActionIcon: ActionIcon.extend({
      defaultProps: { color: 'dark' },
      classNames: (_theme, props) => graphiteControl(props),
    }),
    Combobox: Combobox.extend({
      defaultProps: { position: 'bottom-start' },
      styles: comboboxStyles,
    }),
    Select: Select.extend({ styles: comboboxStyles }),
    MultiSelect: MultiSelect.extend({ styles: comboboxStyles }),
    Autocomplete: Autocomplete.extend({ styles: comboboxStyles }),
    Badge: Badge.extend({
      styles: (current, props) => {
        const color = parseThemeColor({ color: props.color ?? 'gray', theme: current })
        const palette = color.isThemeColor ? current.colors[color.color] : undefined
        const tone = color.isThemeColor ? chipTones[color.color] : undefined
        return {
          root: {
            '--table-chip-bg': tone ? `var(--app-chip-${tone}-bg)` : palette?.[0] ?? `color-mix(in srgb, ${color.value} 8%, white)`,
            '--table-chip-border': tone ? `var(--app-chip-${tone}-border)` : palette?.[3] ?? `color-mix(in srgb, ${color.value} 30%, white)`,
            '--table-chip-text': tone ? `var(--app-chip-${tone}-text)` : palette?.[9] ?? `color-mix(in srgb, ${color.value} 65%, black)`,
          },
        }
      },
    }),
    Alert: Alert.extend({ classNames: { root: 'app-alert' } }),
    Modal: Modal.extend({
      defaultProps: {
        radius: 16,
        overlayProps: { backgroundOpacity: 0.25, blur: 2 },
        transitionProps: { transition: 'pop', duration: 220, timingFunction: 'cubic-bezier(0.32, 0.72, 0, 1)' },
      },
    }),
    Drawer: Drawer.extend({
      defaultProps: { overlayProps: { backgroundOpacity: 0.25, blur: 2 } },
    }),
    Tooltip: Tooltip.extend({
      defaultProps: { openDelay: 250 },
      styles: {
        tooltip: { backgroundColor: '#1a1a1a', color: '#ffffff', fontSize: 12 },
      },
    }),
  },
})
