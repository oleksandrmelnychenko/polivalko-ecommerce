import { CatalogSectionTitle } from './CatalogSectionTitle'
import { ActionIcon, Autocomplete, Button, Text, TextInput, Tooltip } from '@mantine/core'
import { IconPlus, IconTrash, IconListDetails } from '@tabler/icons-react'
import { memo, useMemo, type Dispatch, type SetStateAction } from 'react'
import { isBarcodeAttribute, isGlobalGtin } from '@polivalko/shared/lib/gtin'
import { isValidEan13 } from '@/shared/lib/barcodes'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { getAttributeNames, type ProductAttribute } from '../api/catalogApi'
import { newAttributeRow, type AttributeRow } from '../lib/attributeRows'

type ProductEditorAttributesProps = {
  attributes: AttributeRow[]
  setAttributes: Dispatch<SetStateAction<AttributeRow[]>>
  categoryId: string
  readOnly: boolean
  error?: string
}

const AttributeEditorRow = memo(function AttributeEditorRow({ attribute, index, suggestions, readOnly, setAttributes }: {
  attribute: AttributeRow
  index: number
  suggestions: string[]
  readOnly: boolean
  setAttributes: ProductEditorAttributesProps['setAttributes']
}) {
  function change(key: number, patch: Partial<ProductAttribute>) {
    setAttributes((list) => list.map((attribute) => (attribute.key === key ? { ...attribute, ...patch } : attribute)))
  }

  return (
    <div className="catalog-attr-row" role="listitem">
      <Autocomplete
        aria-label={`Назва характеристики ${index + 1}`}
        value={attribute.name}
        data={suggestions}
        filter={smartOptionsFilter}
        maxLength={100}
        limit={12}
        comboboxProps={{ withinPortal: true }}
        onChange={(value) => change(attribute.key, { name: value })}
      />
      <TextInput aria-label={`Значення характеристики ${index + 1}`} value={attribute.value} maxLength={300} onChange={(event) => change(attribute.key, { value: event.currentTarget.value })} />
      {readOnly ? null : (
        <Tooltip label="Прибрати">
          <ActionIcon
            variant="subtle"
            color="gray"
            size={36}
            className="catalog-attr-remove"
            aria-label={`Прибрати «${attribute.name || `характеристику ${index + 1}`}»`}
            onClick={() => setAttributes((list) => list.filter((item) => item.key !== attribute.key))}
          >
            <IconTrash size={16} stroke={1.7} />
          </ActionIcon>
        </Tooltip>
      )}
      {isBarcodeAttribute(attribute.name) && attribute.value.trim() && !isGlobalGtin(attribute.value.trim()) ? (
        isValidEan13(attribute.value.trim()) && attribute.value.trim().startsWith('2') ? (
          <Text size="xs" c="dimmed" className="catalog-attr-note">
            Внутрішній штрихкод магазину (префікс 200) — працює на касі й цінниках, у Google Merchant не передається.
          </Text>
        ) : (
          <Text size="xs" c="orange.8" className="catalog-attr-note">
            Це не схоже на коректний штрихкод EAN-13 (перевірте контрольну цифру), тому Google його не отримає.
          </Text>
        )
      ) : null}
    </div>
  )
})

export const ProductEditorAttributes = memo(function ProductEditorAttributes({ attributes, setAttributes, categoryId, readOnly, error }: ProductEditorAttributesProps) {
  const names = useApiQuery(`catalog-attribute-names:${categoryId}`, () => getAttributeNames(categoryId || undefined), { enabled: !readOnly })
  // Editing a value leaves the autocomplete options for every other row unchanged.
  const nameKey = JSON.stringify(attributes.map((attribute) => attribute.name.trim().toLowerCase()))
  const suggestions = useMemo(() => {
    const used = new Set<string>(JSON.parse(nameKey))
    return (names.data ?? []).map((entry) => entry.name).filter((name) => !used.has(name.trim().toLowerCase()))
  }, [nameKey, names.data])

  return (
    <section className="catalog-card" aria-labelledby="attributes-title">
      <CatalogSectionTitle id="attributes-title" icon={IconListDetails}>Характеристики</CatalogSectionTitle>
      {attributes.length > 0 ? (
        <div className="catalog-attr-list" role="list">
          <div className="catalog-attr-head" aria-hidden="true">
            <span>Назва</span>
            <span>Значення</span>
          </div>
          {attributes.map((attribute, index) => (
            <AttributeEditorRow
              key={attribute.key}
              attribute={attribute}
              index={index}
              suggestions={suggestions}
              readOnly={readOnly}
              setAttributes={setAttributes}
            />
          ))}
        </div>
      ) : (
        <Text size="sm" c="dimmed">
          Характеристик ще немає.
        </Text>
      )}
      <Text size="xs" c="dimmed" mt={6}>
        Порядок тут такий самий, як на сторінці товару. Заводський штрихкод записуйте в характеристику «Штрихкод»: сайт передасть його в Google.
      </Text>
      {error ? (
        <Text size="xs" c="red" mt={6} role="alert">
          {error}
        </Text>
      ) : null}
      {readOnly ? null : (
        <Button
          mt="sm"
          size="xs"
          variant="default"
          leftSection={<IconPlus size={14} stroke={1.8} />}
          onClick={() => setAttributes((list) => [...list, newAttributeRow()])}
        >
          Додати характеристику
        </Button>
      )}
    </section>
  )
})
