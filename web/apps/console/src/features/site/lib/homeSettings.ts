import { safeSiteOrHttpUrl } from '@polivalko/shared/lib/safe-url'
import type { HomeBlock, HomeBlockKey, HomeItem, HomeSettings } from '../api/siteApi'
import { invalidPeriod, periodDay, periodEnd, periodStart } from './period'

export const HOME_BLOCKS: Record<HomeBlockKey, { name: string; hint: string }> = {
  hero: { name: 'Слайдер першого екрана', hint: 'Банери з розділу «Сайт → Банери»' },
  offers: { name: 'Знижки', hint: 'Товари, у яких стара ціна вища за поточну' },
  collections: { name: 'Добірки', hint: 'Видимі добірки з «Каталог → Добірки», у їхньому порядку' },
  categories: { name: 'Розділи каталогу', hint: 'Плитки категорій верхнього рівня' },
  perks: { name: 'Переваги', hint: 'Пункти про доставку, самовивіз і оплату' },
  services: { name: 'Послуги для саду', hint: 'Напрями з розділу «Сайт → Послуги»' },
  steps: { name: 'Як замовити', hint: 'Кроки покупки' },
  visit: { name: 'Наш магазин', hint: 'Адреса, графік і телефон з «Налаштування → Магазин»' },
}

export const DEFAULT_BLOCK_ORDER: HomeBlockKey[] = ['hero', 'perks', 'categories', 'collections', 'offers', 'services', 'steps', 'visit']

export const DEFAULT_PERKS: HomeItem[] = [
  { title: 'Доставка по Україні', text: "Нова пошта: відділення, поштомат або кур'єр. Доставку оплачуєте за тарифами перевізника." },
  { title: 'Самовивіз', text: 'Безкоштовно. Забирайте, коли менеджер повідомить, що замовлення зібране.' },
  { title: 'Оплата', text: 'Карткою на сайті, післяплатою на Новій пошті або в магазині.' },
  { title: 'Підтвердження замовлення', text: 'Перед підтвердженням перевіряємо ціну й наявність товарів.' },
]

export const DEFAULT_STEPS: HomeItem[] = [
  { title: 'Оберіть товари', text: 'Знайдіть товар за назвою чи артикулом або відкрийте потрібний розділ каталогу.' },
  { title: 'Оформіть без реєстрації', text: 'Вкажіть контакти, спосіб отримання та оплати.' },
  { title: 'Отримайте замовлення', text: 'Доставка Новою поштою або безкоштовний самовивіз із магазину.' },
]

export const DEFAULT_VISIT: HomeItem = { title: 'Наш магазин', text: 'Товар можна подивитися перед покупкою, а замовлення забрати безкоштовно.' }

export type AnnouncementTheme = 'promo' | 'dark' | 'season' | 'urgent'

export const ANNOUNCEMENT_THEMES: { value: AnnouncementTheme; label: string; hint: string }[] = [
  { value: 'promo', label: 'Акція', hint: 'Яскравий зелений градієнт' },
  { value: 'dark', label: 'Преміум', hint: 'Контрастний темний' },
  { value: 'season', label: 'Сезон', hint: 'Спокійний зелений' },
  { value: 'urgent', label: 'Термінове', hint: 'Яскравий оранжево-червоний' },
]

export function normalizeAnnouncementTheme(value: string | null | undefined): AnnouncementTheme {
  return value === 'dark' || value === 'season' || value === 'urgent' ? value : 'promo'
}

export const LIMITS = {
  announcementText: 160,
  announcementBadge: 24,
  announcementButton: 32,
  announcements: 10,
  link: 300,
  itemTitle: 80,
  itemText: 300,
  visitTitle: 80,
  visitText: 200,
  perks: 6,
  steps: 6,
} as const

export type ItemRow = HomeItem & { id: string }

export type AnnouncementRow = {
  id: string
  text: string
  link: string
  isActive: boolean
  from: string
  to: string
  theme: AnnouncementTheme
  badge: string
  buttonLabel: string
  dismissible: boolean
}

export type HomeForm = {
  blocks: HomeBlock[]
  announcements: AnnouncementRow[]
  announcementIntervalSeconds: number
  perks: ItemRow[]
  steps: ItemRow[]
  visit: HomeItem
}

let rowSeed = 0

export function newAnnouncementRow(initial?: Partial<Omit<AnnouncementRow, 'id'>>): AnnouncementRow {
  rowSeed += 1
  return {
    id: `ann-${rowSeed}`,
    text: initial?.text ?? '',
    link: initial?.link ?? '',
    isActive: initial?.isActive ?? true,
    from: initial?.from ?? '',
    to: initial?.to ?? '',
    theme: initial?.theme ?? 'promo',
    badge: initial?.badge ?? '',
    buttonLabel: initial?.buttonLabel ?? '',
    dismissible: initial?.dismissible ?? true,
  }
}

export function itemRows(items: HomeItem[]): ItemRow[] {
  return items.map((item) => newItemRow(item))
}

export function newItemRow(item: HomeItem = { title: '', text: '' }): ItemRow {
  rowSeed += 1
  return { id: `row-${rowSeed}`, title: item.title ?? '', text: item.text ?? '' }
}

export function blockName(key: string): string {
  return key in HOME_BLOCKS ? HOME_BLOCKS[key as HomeBlockKey].name : key
}

export function blockHint(key: string): string {
  return key in HOME_BLOCKS ? HOME_BLOCKS[key as HomeBlockKey].hint : ''
}

export function toHomeForm(value: Partial<HomeSettings> | undefined): HomeForm {
  const rawList = value?.announcements?.length
    ? value.announcements
    : value?.announcement
      ? [value.announcement]
      : []

  const announcements = rawList.length
    ? rawList.map((item) =>
        newAnnouncementRow({
          text: item?.text ?? '',
          link: item?.link ?? '',
          isActive: item?.isActive ?? false,
          from: periodDay(item?.startsAt),
          to: periodDay(item?.endsAt),
          theme: normalizeAnnouncementTheme(item?.theme),
          badge: item?.badge ?? '',
          buttonLabel: item?.buttonLabel ?? '',
          dismissible: item?.dismissible ?? true,
        }),
      )
    : [newAnnouncementRow({ isActive: false })]

  const interval = value?.announcementIntervalSeconds
  return {
    blocks: normalizeBlocks(value?.blocks),
    announcements,
    announcementIntervalSeconds: typeof interval === 'number' && interval >= 3 && interval <= 30 ? interval : 5,
    perks: itemRows(value?.perks ?? DEFAULT_PERKS),
    steps: itemRows(value?.steps ?? DEFAULT_STEPS),
    visit: { title: value?.visit?.title ?? DEFAULT_VISIT.title, text: value?.visit?.text ?? DEFAULT_VISIT.text },
  }
}

export function toHomeBody(form: HomeForm): HomeSettings {
  const clean = (items: ItemRow[]) => items.map((item) => ({ title: item.title.trim(), text: item.text.trim() }))
  const announcements = form.announcements.map((item) => ({
    text: item.text.trim(),
    link: item.link.trim() || null,
    isActive: item.isActive,
    startsAt: periodStart(item.from),
    endsAt: periodEnd(item.to),
    theme: item.theme,
    badge: item.badge.trim() || null,
    buttonLabel: item.buttonLabel.trim() || null,
    dismissible: item.dismissible,
  }))
  const primary = announcements[0] ?? {
    text: '',
    link: null,
    isActive: false,
    startsAt: null,
    endsAt: null,
    theme: 'promo',
    badge: null,
    buttonLabel: null,
    dismissible: true,
  }
  return {
    blocks: form.blocks.map((block) => ({ key: block.key, visible: block.visible })),
    announcement: primary,
    announcements,
    announcementIntervalSeconds: Math.min(30, Math.max(3, Math.round(form.announcementIntervalSeconds || 5))),
    perks: clean(form.perks),
    steps: clean(form.steps),
    visit: { title: form.visit.title.trim(), text: form.visit.text.trim() },
  }
}

export function validateHome(form: HomeForm): Record<string, string> {
  const errors: Record<string, string> = {}
  form.announcements.forEach((item, index) => {
    if (item.isActive && !item.text.trim()) errors[`announcements.${index}.text`] = 'Вкажіть текст оголошення або вимкніть його.'
    if (item.link.trim() && !isLink(item.link.trim())) errors[`announcements.${index}.link`] = 'Посилання має починатися з / або https://.'
    if (invalidPeriod(item.from, item.to)) errors[`announcements.${index}.endsAt`] = 'Дата завершення раніше за дату початку.'
  })
  checkItems(form.perks, 'perks', errors)
  checkItems(form.steps, 'steps', errors)
  if (!form.visit.title.trim()) errors['visit.title'] = 'Вкажіть заголовок блоку.'
  return errors
}

export function isLink(value: string): boolean {
  return Boolean(safeSiteOrHttpUrl(value))
}

function checkItems(items: ItemRow[], prefix: string, errors: Record<string, string>) {
  items.forEach((item, index) => {
    if (!item.title.trim()) errors[`${prefix}.${index}.title`] = 'Вкажіть заголовок.'
  })
}

function normalizeBlocks(blocks: HomeBlock[] | undefined): HomeBlock[] {
  const list = (blocks ?? []).filter((block, index, all) => block.key && all.findIndex((item) => item.key === block.key) === index)
  const seen = new Set(list.map((block) => block.key))
  return [...list.map((block) => ({ key: block.key, visible: Boolean(block.visible) })), ...DEFAULT_BLOCK_ORDER.filter((key) => !seen.has(key)).map((key) => ({ key, visible: true }))]
}

export function moveItem<T>(list: T[], index: number, delta: number): T[] {
  const target = index + delta
  if (target < 0 || target >= list.length) return list
  const next = [...list]
  const [item] = next.splice(index, 1)
  next.splice(target, 0, item)
  return next
}
