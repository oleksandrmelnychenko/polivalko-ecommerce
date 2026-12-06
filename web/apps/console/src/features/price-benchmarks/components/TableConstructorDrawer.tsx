import {
  ActionIcon,
  Badge,
  Button,
  Checkbox,
  Drawer,
  Group,
  SegmentedControl,
  Slider,
  Stack,
  Switch,
  Text,
  Tooltip,
} from '@mantine/core'
import {
  IconArrowDown,
  IconArrowBarLeft,
  IconArrowBarRight,
  IconArrowUp,
  IconDeviceFloppy,
  IconGripVertical,
  IconMinus,
  IconPinnedOff,
  IconPlus,
  IconRotate2,
} from '@tabler/icons-react'
import { useState } from 'react'
import type {
  ColumnLayoutItemDto,
  PriceBenchmarkSiteDto,
  TableColumnPin,
  TableDensity,
  TableGroupBy,
  WorkspaceTableConfigDto,
} from '../api/types'
import { DEFAULT_TABLE_CONFIG, reconcileColumnLayout, resolveTableColumns } from '../lib/tableLayout'

export type TableConstructorDrawerProps = {
  opened: boolean
  tableConfig: WorkspaceTableConfigDto
  sites: readonly PriceBenchmarkSiteDto[]
  activeSiteIds: readonly string[]
  canEdit: boolean
  configDirty: boolean
  saving: boolean
  onClose: () => void
  onChange: (next: WorkspaceTableConfigDto) => void
  onSave: () => void
}

export function TableConstructorDrawer({
  opened,
  tableConfig,
  sites,
  activeSiteIds,
  canEdit,
  configDirty,
  saving,
  onClose,
  onChange,
  onSave,
}: TableConstructorDrawerProps) {
  const [dragIndex, setDragIndex] = useState<number | null>(null)
  const [overIndex, setOverIndex] = useState<number | null>(null)

  const resolved = resolveTableColumns(tableConfig.columns, sites)

  function updateColumns(mutator: (cols: ColumnLayoutItemDto[]) => ColumnLayoutItemDto[]) {
    const base = resolved.map((col) => ({
      key: col.key,
      visible: col.visible,
      pinned: col.pinned,
      width: col.width,
    }))
    onChange({
      ...tableConfig,
      columns: mutator(base),
    })
  }

  function moveColumn(fromIdx: number, toIdx: number) {
    if (fromIdx === toIdx || toIdx < 0 || toIdx >= resolved.length) return
    updateColumns((cols) => {
      const next = [...cols]
      const [moved] = next.splice(fromIdx, 1)
      if (!moved) return cols
      // Match target's pin zone so drag/move across zones feels natural
      const targetNeighbor = next[Math.min(toIdx, next.length - 1)]
      if (targetNeighbor && moved.pinned !== targetNeighbor.pinned) {
        moved.pinned = targetNeighbor.pinned
      }
      next.splice(toIdx, 0, moved)
      return next
    })
  }

  function setColumnPin(key: string, pin: TableColumnPin) {
    updateColumns((cols) =>
      cols.map((c) => (c.key === key ? { ...c, pinned: pin } : c)),
    )
  }

  function toggleVisible(key: string, visible: boolean) {
    updateColumns((cols) =>
      cols.map((c) => (c.key === key ? { ...c, visible } : c)),
    )
  }

  function adjustWidth(key: string, minWidth: number, delta: number) {
    updateColumns((cols) =>
      cols.map((c) =>
        c.key === key
          ? { ...c, width: Math.min(480, Math.max(minWidth, (c.width ?? minWidth) + delta)) }
          : c,
      ),
    )
  }

  function handleResetDefault() {
    onChange({
      ...DEFAULT_TABLE_CONFIG,
      columns: reconcileColumnLayout(DEFAULT_TABLE_CONFIG.columns, sites, activeSiteIds),
    })
  }

  return (
    <Drawer
      opened={opened}
      onClose={onClose}
      position="right"
      size={436}
      title={
        <Text fw={700} size="md">
          Конструктор таблиці звірки
        </Text>
      }
    >
      <Stack gap={16} pb={16}>
        <div className="pb-drawer-section">
          <Text size="xs" fw={700} c="dimmed" mb={6}>
            ЩІЛЬНІСТЬ ТА ГРУПУВАННЯ РЯДКІВ
          </Text>
          <Stack gap={10}>
            <div>
              <Text size="xs" fw={600} mb={4}>
                Висота рядків
              </Text>
              <SegmentedControl
                fullWidth
                size="xs"
                value={tableConfig.density}
                onChange={(v) => onChange({ ...tableConfig, density: v as TableDensity })}
                data={[
                  { value: 'compact', label: 'Компактна' },
                  { value: 'comfortable', label: 'Звичайна' },
                ]}
              />
            </div>

            <div>
              <Text size="xs" fw={600} mb={4}>
                Групування товарів
              </Text>
              <SegmentedControl
                fullWidth
                size="xs"
                value={tableConfig.groupBy}
                onChange={(v) => onChange({ ...tableConfig, groupBy: v as TableGroupBy })}
                data={[
                  { value: 'none', label: 'Без групування' },
                  { value: 'category', label: 'За підкатегорією' },
                  { value: 'brand', label: 'За брендом' },
                ]}
              />
            </div>
          </Stack>
        </div>

        <div className="pb-drawer-section">
          <Text size="xs" fw={700} c="dimmed" mb={8}>
            ІНДИКАЦІЯ ТА АНАЛІТИКА
          </Text>
          <Stack gap={12}>
            <div>
              <Group justify="space-between" mb={4}>
                <Text size="xs" fw={600}>
                  Поріг тривоги перевищення ціни
                </Text>
                <Badge size="sm" variant="light" color="red">
                  +{tableConfig.highlightThresholdPct}%
                </Badge>
              </Group>
              <Slider
                color="brand"
                min={1}
                max={30}
                step={1}
                value={tableConfig.highlightThresholdPct}
                onChange={(val) => onChange({ ...tableConfig, highlightThresholdPct: val })}
                marks={[
                  { value: 3, label: '3%' },
                  { value: 10, label: '10%' },
                  { value: 20, label: '20%' },
                ]}
              />
            </div>

            <Switch
              mt={8}
              size="xs"
              color="brand"
              label="Показувати міні-графіки історії цін (sparklines)"
              checked={tableConfig.showSparklines}
              onChange={(e) => onChange({ ...tableConfig, showSparklines: e.currentTarget.checked })}
            />
          </Stack>
        </div>

        <div className="pb-drawer-section">
          <Group justify="space-between" mb={8}>
            <Text size="xs" fw={700} c="dimmed">
              КОЛОНКИ (ПОРЯДОК, ЗАКРІПЛЕННЯ, ШИРИНА)
            </Text>
            <Button
              size="compact-xs"
              variant="subtle"
              color="gray"
              leftSection={<IconRotate2 size={12} />}
              onClick={handleResetDefault}
            >
              За замовчуванням
            </Button>
          </Group>

          <div className="pb-col-constructor-list">
            {resolved.map((col, idx) => {
              const isProductCol = col.key === 'product'
              const isDropTarget = overIndex === idx && dragIndex !== null && dragIndex !== idx

              return (
                <div
                  key={col.key}
                  draggable
                  onDragStart={() => setDragIndex(idx)}
                  onDragOver={(e) => {
                    e.preventDefault()
                    setOverIndex(idx)
                  }}
                  onDragLeave={() => {
                    if (overIndex === idx) setOverIndex(null)
                  }}
                  onDrop={(e) => {
                    e.preventDefault()
                    if (dragIndex !== null) moveColumn(dragIndex, idx)
                    setDragIndex(null)
                    setOverIndex(null)
                  }}
                  onDragEnd={() => {
                    setDragIndex(null)
                    setOverIndex(null)
                  }}
                  className={[
                    'pb-col-item',
                    !col.visible ? 'is-hidden' : '',
                    isDropTarget ? 'is-drop-target' : '',
                  ]
                    .filter(Boolean)
                    .join(' ')}
                >
                  <div className="pb-col-item-main">
                    <span className="pb-col-grip" title="Перетягніть для зміни порядку">
                      <IconGripVertical size={14} />
                    </span>
                    <Checkbox
                      size="xs"
                      checked={col.visible}
                      disabled={isProductCol}
                      aria-label={`Показувати колонку ${col.label}`}
                      onChange={(e) => toggleVisible(col.key, e.currentTarget.checked)}
                    />
                    {col.site ? (
                      <span
                        className="pb-site-dot"
                        style={{ backgroundColor: col.site.color || '#00a046' }}
                      />
                    ) : null}
                    <span className="pb-col-name" title={col.label}>
                      {col.label}
                    </span>
                    {col.pinned ? (
                      <Badge size="xs" variant="light" color={col.pinned === 'left' ? 'teal' : 'blue'}>
                        {col.pinned === 'left' ? 'Ліворуч' : 'Праворуч'}
                      </Badge>
                    ) : null}
                  </div>

                  <div className="pb-col-item-controls">
                    <div className="pb-col-width-box">
                      <ActionIcon
                        size={20}
                        variant="subtle"
                        color="gray"
                        aria-label="Зменшити ширину"
                        onClick={() => adjustWidth(col.key, col.minWidth, -20)}
                      >
                        <IconMinus size={11} />
                      </ActionIcon>
                      <span className="pb-col-width-val">{col.width}px</span>
                      <ActionIcon
                        size={20}
                        variant="subtle"
                        color="gray"
                        aria-label="Збільшити ширину"
                        onClick={() => adjustWidth(col.key, col.minWidth, 20)}
                      >
                        <IconPlus size={11} />
                      </ActionIcon>
                    </div>

                    <Group gap={2} wrap="nowrap">
                      <Tooltip label="Закріпити ліворуч">
                        <ActionIcon
                          size={22}
                          variant={col.pinned === 'left' ? 'filled' : 'subtle'}
                          color={col.pinned === 'left' ? 'brand' : 'gray'}
                          aria-label="Закріпити ліворуч"
                          onClick={() => setColumnPin(col.key, col.pinned === 'left' ? null : 'left')}
                        >
                          <IconArrowBarLeft size={13} />
                        </ActionIcon>
                      </Tooltip>
                      <Tooltip label="Відкріпити">
                        <ActionIcon
                          size={22}
                          variant={col.pinned === null ? 'light' : 'subtle'}
                          color="gray"
                          aria-label="Відкріпити"
                          disabled={col.pinned === null}
                          onClick={() => setColumnPin(col.key, null)}
                        >
                          <IconPinnedOff size={13} />
                        </ActionIcon>
                      </Tooltip>
                      <Tooltip label="Закріпити праворуч">
                        <ActionIcon
                          size={22}
                          variant={col.pinned === 'right' ? 'filled' : 'subtle'}
                          color={col.pinned === 'right' ? 'brand' : 'gray'}
                          aria-label="Закріпити праворуч"
                          onClick={() => setColumnPin(col.key, col.pinned === 'right' ? null : 'right')}
                        >
                          <IconArrowBarRight size={13} />
                        </ActionIcon>
                      </Tooltip>
                    </Group>

                    <Group gap={2} wrap="nowrap">
                      <ActionIcon
                        size={22}
                        variant="subtle"
                        color="gray"
                        disabled={idx === 0}
                        aria-label="Перемістити вище"
                        onClick={() => moveColumn(idx, idx - 1)}
                      >
                        <IconArrowUp size={13} />
                      </ActionIcon>
                      <ActionIcon
                        size={22}
                        variant="subtle"
                        color="gray"
                        disabled={idx === resolved.length - 1}
                        aria-label="Перемістити нижче"
                        onClick={() => moveColumn(idx, idx + 1)}
                      >
                        <IconArrowDown size={13} />
                      </ActionIcon>
                    </Group>
                  </div>
                </div>
              )
            })}
          </div>
        </div>

        {canEdit ? (
          <Group justify="space-between" pt={6}>
            <Button variant="default" size="sm" onClick={onClose}>
              Закрити
            </Button>
            <Button
              color="brand"
              size="sm"
              leftSection={<IconDeviceFloppy size={15} />}
              loading={saving}
              disabled={!configDirty}
              onClick={onSave}
            >
              Зберегти вигляд таблиці
            </Button>
          </Group>
        ) : null}
      </Stack>
    </Drawer>
  )
}
