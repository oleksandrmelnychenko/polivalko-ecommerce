import { Stack, Textarea, TextInput } from '@mantine/core'
import { IconSearch } from '@tabler/icons-react'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { SnippetLength } from '@/shared/ui/site/SnippetLength'
import { clipSnippet } from '@/shared/ui/site/seoSnippetText'
import { siteUrl } from '@/shared/lib/siteUrl'
import { fieldError, type FieldErrors } from '@/shared/lib/useSaveForm'

const SEO_TITLE_LIMIT = 60
const SEO_DESCRIPTION_LIMIT = 160
const SHOP_SUFFIX = ' | Poli-Valko'
const HAS_SHOP_NAME = /poli[\s-]*valko[\s.!?»"')]*$/i

function withShopSuffix(title: string): string {
  const clean = title.trim() || 'Без заголовка'
  return HAS_SHOP_NAME.test(clean) ? clean : `${clean}${SHOP_SUFFIX}`
}

type PageSeoFieldsProps = {
  slug: string
  title: string
  lead: string
  seoTitle: string
  seoDescription: string
  errors: FieldErrors
  onChange: (field: 'seoTitle' | 'seoDescription', value: string) => void
}

export function PageSeoFields({ slug, title, lead, seoTitle, seoDescription, errors, onChange }: PageSeoFieldsProps) {
  const ownTitle = seoTitle.trim()
  const shownTitle = withShopSuffix(ownTitle || title)
  const previewTitle = clipSnippet(shownTitle, SEO_TITLE_LIMIT)
  const ownDescription = seoDescription.trim()
  const rawDescription = ownDescription || lead.trim()
  const previewDescription = rawDescription ? clipSnippet(rawDescription, SEO_DESCRIPTION_LIMIT, { preferSentence: true }) : ''

  return (
    <fieldset className="content-fieldset content-seo">
      <legend><MetricLabel icon={IconSearch}>Пошук (SEO)</MetricLabel></legend>
      <Stack gap="sm">
        <TextInput
          label="SEO-заголовок"
          placeholder={title}
          description={<SnippetLength length={ownTitle ? shownTitle.length : previewTitle.length} target={SEO_TITLE_LIMIT} auto={!ownTitle} />}
          inputWrapperOrder={['label', 'input', 'description', 'error']}
          value={seoTitle}
          maxLength={200}
          error={fieldError(errors, 'seoTitle')}
          onChange={(event) => onChange('seoTitle', event.currentTarget.value)}
        />
        <Textarea
          label="SEO-опис"
          placeholder={lead}
          description={<SnippetLength length={ownDescription ? ownDescription.length : previewDescription.length} target={SEO_DESCRIPTION_LIMIT} auto={!ownDescription} />}
          inputWrapperOrder={['label', 'input', 'description', 'error']}
          value={seoDescription}
          maxLength={500}
          autosize
          minRows={2}
          error={fieldError(errors, 'seoDescription')}
          onChange={(event) => onChange('seoDescription', event.currentTarget.value)}
        />
        <figure className="content-snippet" aria-label="Приблизний вигляд у пошуку Google">
          <span className="content-snippet-site">Poli-Valko</span>
          <span className="content-snippet-url">{siteUrl(`/${slug}`)}</span>
          <span className="content-snippet-title">{previewTitle}</span>
          <span className="content-snippet-description">{previewDescription || 'Опису немає: Google візьме уривок тексту зі сторінки.'}</span>
        </figure>
      </Stack>
    </fieldset>
  )
}
