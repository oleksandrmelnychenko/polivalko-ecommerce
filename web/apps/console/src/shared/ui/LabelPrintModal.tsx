import { ActionIcon, Button, Checkbox, Group, NumberInput, Select, Stack, Switch, Table, Text } from '@mantine/core'
import { IconBarcode, IconMinus, IconPlus, IconPrinter } from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import { printHtmlDocument, renderBarcodeSvg } from '@/shared/lib/barcodes'
import { AppEditorModal } from './AppEditorModal'
import { MetricLabel } from './MetricCard'

export type LabelPrintItem = {
  id: string
  name: string
  sku: string
  barcode: string | null
  price: number | null
  unit?: string | null
  quantity: number
}

type LabelFormatKey = '58x40' | '58x30' | '40x25' | '30x20' | 'a4-3x8' | 'a4-4x10'

const FORMAT_OPTIONS: Array<{
  value: LabelFormatKey
  label: string
  kind: 'thermal' | 'a4'
  widthMm: number
  heightMm: number
  cols?: number
  rows?: number
}> = [
  { value: '58x40', label: 'Термоетикетка 58×40 мм (Xprinter)', kind: 'thermal', widthMm: 58, heightMm: 40 },
  { value: '58x30', label: 'Термоетикетка 58×30 мм', kind: 'thermal', widthMm: 58, heightMm: 30 },
  { value: '40x25', label: 'Термоетикетка 40×25 мм', kind: 'thermal', widthMm: 40, heightMm: 25 },
  { value: '30x20', label: 'Міні-етикетка 30×20 мм', kind: 'thermal', widthMm: 30, heightMm: 20 },
  { value: 'a4-3x8', label: 'Поличні цінники A4 (3×8 · 24 шт/арк.)', kind: 'a4', widthMm: 64, heightMm: 34, cols: 3, rows: 8 },
  { value: 'a4-4x10', label: 'Етикетки зі штрих-кодом A4 (4×10 · 40 шт/арк.)', kind: 'a4', widthMm: 48, heightMm: 27, cols: 4, rows: 10 },
]

function escapeHtml(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')
}

function formatPriceUah(price: number | null): string {
  if (price === null || !Number.isFinite(price)) return ''
  return new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(price) + ' ₴'
}

function buildLabelHtml(
  items: Array<{ item: LabelPrintItem; copies: number }>,
  formatKey: LabelFormatKey,
  options: { showPrice: boolean; showSku: boolean; showShopName: boolean },
): string {
  const fmt = FORMAT_OPTIONS.find((f) => f.value === formatKey) ?? FORMAT_OPTIONS[0]
  const today = new Intl.DateTimeFormat('uk-UA').format(new Date())
  const expanded: LabelPrintItem[] = []
  for (const { item, copies } of items) {
    const count = Math.max(0, Math.min(500, Math.floor(copies)))
    for (let i = 0; i < count; i++) expanded.push(item)
  }

  const isSmall = fmt.heightMm <= 25
  const barcodeHeight = fmt.heightMm <= 20 ? 22 : fmt.heightMm <= 27 ? 28 : 36

  const renderCard = (item: LabelPrintItem) => {
    const code = (item.barcode?.trim() || item.sku.trim()).trim()
    const svg = code ? renderBarcodeSvg(code, { height: barcodeHeight, showText: true }) : ''
    const priceStr = options.showPrice && item.price !== null ? formatPriceUah(item.price) : ''
    const unitStr = item.unit ? ` / ${escapeHtml(item.unit)}` : ''

    if (formatKey === 'a4-3x8') {
      return `<article class="label label-shelf">
        <div class="shelf-head">
          ${options.showShopName ? '<span class="shop">POLI-VALKO</span>' : '<span></span>'}
          ${options.showSku && item.sku ? `<span class="sku">Арт. ${escapeHtml(item.sku)}</span>` : ''}
        </div>
        <div class="name">${escapeHtml(item.name)}</div>
        <div class="shelf-bottom">
          <div class="barcode">${svg}</div>
          <div class="price-box">
            ${priceStr ? `<div class="price">${escapeHtml(priceStr)}</div><div class="unit">${unitStr ? `ціна${unitStr}` : today}</div>` : `<div class="unit">${today}</div>`}
          </div>
        </div>
      </article>`
    }

    return `<article class="label ${isSmall ? 'label-compact' : ''}">
      <div class="top-row">
        ${options.showShopName && !isSmall ? '<span class="shop">POLI-VALKO</span>' : ''}
        ${options.showSku && item.sku ? `<span class="sku">${escapeHtml(item.sku)}</span>` : ''}
      </div>
      <div class="name">${escapeHtml(item.name)}</div>
      ${priceStr ? `<div class="price">${escapeHtml(priceStr)}${unitStr ? `<span class="unit">${unitStr}</span>` : ''}</div>` : ''}
      <div class="barcode">${svg}</div>
    </article>`
  }

  if (fmt.kind === 'thermal') {
    return `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Друк етикеток ${fmt.widthMm}×${fmt.heightMm}</title>
<style>
  @page { size: ${fmt.widthMm}mm ${fmt.heightMm}mm; margin: 0; }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; color: #000; background: #fff; }
  .label {
    width: ${fmt.widthMm}mm;
    height: ${fmt.heightMm}mm;
    padding: ${isSmall ? '1.2mm 1.5mm' : '1.8mm 2.2mm'};
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    overflow: hidden;
    page-break-after: always;
    break-after: page;
  }
  .label:last-child { page-break-after: auto; break-after: auto; }
  .top-row { display: flex; justify-content: space-between; align-items: center; font-size: ${isSmall ? '6pt' : '7pt'}; color: #333; line-height: 1.1; }
  .shop { font-weight: 700; letter-spacing: 0.04em; }
  .sku { font-family: ui-monospace, monospace; }
  .name {
    font-size: ${fmt.heightMm <= 20 ? '6.5pt' : isSmall ? '7.5pt' : '8.5pt'};
    font-weight: 600;
    line-height: 1.15;
    display: -webkit-box;
    -webkit-line-clamp: 2;
    -webkit-box-orient: vertical;
    overflow: hidden;
  }
  .price { font-size: ${isSmall ? '9.5pt' : '12pt'}; font-weight: 800; line-height: 1.05; text-align: right; }
  .price .unit { font-size: 7pt; font-weight: 500; }
  .barcode { width: 100%; height: ${fmt.heightMm <= 20 ? '9mm' : isSmall ? '11mm' : '15mm'}; display: flex; align-items: center; justify-content: center; }
  .barcode svg { width: 100%; height: 100%; }
</style>
</head>
<body>${expanded.map(renderCard).join('')}</body>
</html>`
  }

  return `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Друк цінників A4</title>
<style>
  @page { size: A4 portrait; margin: 8mm; }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; color: #000; background: #fff; }
  .sheet {
    display: grid;
    grid-template-columns: repeat(${fmt.cols ?? 3}, 1fr);
    gap: 2mm;
  }
  .label {
    height: ${fmt.heightMm}mm;
    border: 0.3mm dashed #777;
    padding: 2mm 2.5mm;
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    overflow: hidden;
    break-inside: avoid;
    page-break-inside: avoid;
  }
  .top-row, .shelf-head { display: flex; justify-content: space-between; align-items: center; font-size: 6.8pt; color: #333; }
  .shop { font-weight: 700; letter-spacing: 0.04em; }
  .sku { font-family: ui-monospace, monospace; }
  .name {
    font-size: ${formatKey === 'a4-3x8' ? '8.5pt' : '7.5pt'};
    font-weight: 600;
    line-height: 1.18;
    display: -webkit-box;
    -webkit-line-clamp: 2;
    -webkit-box-orient: vertical;
    overflow: hidden;
  }
  .shelf-bottom { display: flex; align-items: flex-end; justify-content: space-between; gap: 2mm; }
  .shelf-bottom .barcode { width: 32mm; height: 13mm; flex: 0 0 auto; }
  .price-box { text-align: right; flex: 1 1 auto; }
  .price { font-size: ${formatKey === 'a4-3x8' ? '14pt' : '10.5pt'}; font-weight: 800; line-height: 1.05; }
  .unit { font-size: 6.5pt; color: #444; }
  .barcode { width: 100%; height: 11mm; }
  .barcode svg { width: 100%; height: 100%; }
</style>
</head>
<body><div class="sheet">${expanded.map(renderCard).join('')}</div></body>
</html>`
}

export function LabelPrintModal({
  opened,
  title = 'Друк етикеток і цінників',
  items,
  onClose,
}: {
  opened: boolean
  title?: string
  items: LabelPrintItem[]
  onClose: () => void
}) {
  const [format, setFormat] = useState<LabelFormatKey>('58x40')
  const [showPrice, setShowPrice] = useState(true)
  const [showSku, setShowSku] = useState(true)
  const [showShopName, setShowShopName] = useState(true)
  const [counts, setCounts] = useState<Record<string, number>>(() =>
    Object.fromEntries(items.map((item) => [item.id, Math.max(1, Math.round(item.quantity || 1))])),
  )
  const [selected, setSelected] = useState<Record<string, boolean>>(() =>
    Object.fromEntries(items.map((item) => [item.id, true])),
  )

  const activeItems = useMemo(
    () =>
      items
        .filter((item) => selected[item.id] !== false)
        .map((item) => ({ item, copies: counts[item.id] ?? 1 }))
        .filter((entry) => entry.copies > 0),
    [items, selected, counts],
  )

  const totalLabels = activeItems.reduce((sum, entry) => sum + entry.copies, 0)
  const previewItem = activeItems[0]?.item ?? items[0]
  const previewCode = previewItem ? (previewItem.barcode?.trim() || previewItem.sku.trim()) : ''
  const previewSvg = useMemo(
    () => (previewCode ? renderBarcodeSvg(previewCode, { height: 34, showText: true }) : ''),
    [previewCode],
  )

  function handlePrint() {
    if (totalLabels === 0) return
    const html = buildLabelHtml(activeItems, format, { showPrice, showSku, showShopName })
    printHtmlDocument(html)
  }

  return (
    <AppEditorModal
      opened={opened}
      size="wide"
      title={<MetricLabel icon={IconBarcode}>{title}</MetricLabel>}
      onClose={onClose}
      footer={
        <Group justify="space-between" w="100%">
          <Text size="sm" c="dimmed">
            Усього етикеток до друку: <strong>{totalLabels}</strong>
          </Text>
          <Group gap="xs">
            <Button variant="default" onClick={onClose}>
              Закрити
            </Button>
            <Button leftSection={<IconPrinter size={16} />} disabled={totalLabels === 0} onClick={handlePrint}>
              Друкувати ({totalLabels})
            </Button>
          </Group>
        </Group>
      }
    >
      <Stack gap="md">
        <Group align="end" gap="md" wrap="wrap">
          <Select
            label="Формат етикетки / цінника"
            style={{ flex: '1 1 280px' }}
            allowDeselect={false}
            value={format}
            data={FORMAT_OPTIONS.map((f) => ({ value: f.value, label: f.label }))}
            onChange={(val) => val && setFormat(val as LabelFormatKey)}
          />
          <Group gap="md" pb={4}>
            <Switch label="Ціна" checked={showPrice} onChange={(e) => setShowPrice(e.currentTarget.checked)} />
            <Switch label="Артикул" checked={showSku} onChange={(e) => setShowSku(e.currentTarget.checked)} />
            <Switch label="Poli-Valko" checked={showShopName} onChange={(e) => setShowShopName(e.currentTarget.checked)} />
          </Group>
        </Group>

        {previewItem ? (
          <div
            style={{
              display: 'flex',
              justifyContent: 'center',
              padding: 12,
              borderRadius: 12,
              background: 'var(--app-ground)',
              border: '1px solid var(--app-line)',
            }}
          >
            <div
              style={{
                width: 240,
                padding: '10px 12px',
                borderRadius: 8,
                background: 'white',
                border: '1px dashed #999',
                display: 'flex',
                flexDirection: 'column',
                gap: 4,
              }}
            >
              <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10, color: '#555' }}>
                <span>{showShopName ? 'POLI-VALKO' : ''}</span>
                <span style={{ fontFamily: 'var(--font-money)' }}>{showSku ? previewItem.sku : ''}</span>
              </div>
              <div style={{ fontSize: 12, fontWeight: 600, lineHeight: 1.25 }}>{previewItem.name}</div>
              {showPrice && previewItem.price !== null ? (
                <div style={{ fontSize: 16, fontWeight: 800, textAlign: 'right' }}>
                  {formatPriceUah(previewItem.price)}
                </div>
              ) : null}
              {previewSvg ? (
                <div style={{ height: 54 }} dangerouslySetInnerHTML={{ __html: previewSvg }} />
              ) : (
                <Text size="xs" c="dimmed" ta="center">Немає штрихкоду / артикулу</Text>
              )}
            </div>
          </div>
        ) : null}

        {items.length > 1 ? (
          <Group justify="space-between" gap="xs" wrap="wrap">
            <Text size="xs" c="dimmed">
              Оберіть товари й кількість етикеток (для товарів без штрихкоду друкується Code 128 за артикулом).
            </Text>
            <Group gap="xs">
              <Button
                size="compact-xs"
                variant="default"
                onClick={() => setCounts(Object.fromEntries(items.map((i) => [i.id, 1])))}
              >
                Усім по 1 шт
              </Button>
              <Button
                size="compact-xs"
                variant="default"
                onClick={() => setCounts(Object.fromEntries(items.map((i) => [i.id, Math.max(1, Math.round(i.quantity || 1))])))}
              >
                За кількістю в документі
              </Button>
            </Group>
          </Group>
        ) : (
          <Group gap="xs">
            <Text size="xs" c="dimmed">Швидко задати кількість:</Text>
            {[1, 5, 10, 20, 50].map((n) => (
              <Button
                key={n}
                size="compact-xs"
                variant={counts[items[0]?.id ?? ''] === n ? 'filled' : 'default'}
                onClick={() => items[0] && setCounts({ [items[0].id]: n })}
              >
                {n} шт
              </Button>
            ))}
          </Group>
        )}

        <Table striped highlightOnHover verticalSpacing="xs">
          <Table.Thead>
            <Table.Tr>
              {items.length > 1 ? <Table.Th style={{ width: 32 }} /> : null}
              <Table.Th>Товар</Table.Th>
              <Table.Th>Штрихкод</Table.Th>
              <Table.Th style={{ textAlign: 'right' }}>Ціна</Table.Th>
              <Table.Th style={{ width: 150, textAlign: 'right' }}>Копій</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {items.map((item) => {
              const checked = selected[item.id] !== false
              const qty = counts[item.id] ?? 1
              return (
                <Table.Tr key={item.id} style={{ opacity: checked ? 1 : 0.45 }}>
                  {items.length > 1 ? (
                    <Table.Td>
                      <Checkbox
                        aria-label={`Друкувати ${item.name}`}
                        checked={checked}
                        onChange={(e) => setSelected((prev) => ({ ...prev, [item.id]: e.currentTarget.checked }))}
                      />
                    </Table.Td>
                  ) : null}
                  <Table.Td>
                    <Text size="sm" fw={500}>{item.name}</Text>
                    {item.sku ? <Text size="xs" c="dimmed">Арт. {item.sku}</Text> : null}
                  </Table.Td>
                  <Table.Td>
                    <Text size="xs" ff="monospace">
                      {item.barcode || (item.sku ? `${item.sku} (Code128)` : '—')}
                    </Text>
                  </Table.Td>
                  <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>
                    {item.price !== null ? formatPriceUah(item.price) : '—'}
                  </Table.Td>
                  <Table.Td>
                    <Group gap={4} justify="flex-end" wrap="nowrap">
                      <ActionIcon
                        size="sm"
                        variant="default"
                        aria-label="Зменшити кількість"
                        disabled={!checked || qty <= 0}
                        onClick={() => setCounts((prev) => ({ ...prev, [item.id]: Math.max(0, (prev[item.id] ?? 1) - 1) }))}
                      >
                        <IconMinus size={12} />
                      </ActionIcon>
                      <NumberInput
                        size="xs"
                        w={62}
                        min={0}
                        max={500}
                        hideControls
                        disabled={!checked}
                        value={qty}
                        onChange={(val) => setCounts((prev) => ({ ...prev, [item.id]: typeof val === 'number' ? val : 0 }))}
                      />
                      <ActionIcon
                        size="sm"
                        variant="default"
                        aria-label="Збільшити кількість"
                        disabled={!checked || qty >= 500}
                        onClick={() => setCounts((prev) => ({ ...prev, [item.id]: Math.min(500, (prev[item.id] ?? 1) + 1) }))}
                      >
                        <IconPlus size={12} />
                      </ActionIcon>
                    </Group>
                  </Table.Td>
                </Table.Tr>
              )
            })}
          </Table.Tbody>
        </Table>
      </Stack>
    </AppEditorModal>
  )
}
