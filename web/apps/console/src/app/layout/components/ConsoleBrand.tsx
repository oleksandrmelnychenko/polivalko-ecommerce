import { Tooltip } from '@mantine/core'
import Image from 'next/image'
import { Link } from 'react-router-dom'

const CONSOLE_VERSION = process.env.NEXT_PUBLIC_CONSOLE_VERSION ?? '1.0.0'
const CONSOLE_RELEASE_DATE = process.env.NEXT_PUBLIC_CONSOLE_RELEASE_DATE ?? ''
const CONSOLE_RELEASE_DATETIME = process.env.NEXT_PUBLIC_CONSOLE_RELEASE_DATETIME ?? CONSOLE_RELEASE_DATE

export function ConsoleBrand({ onClick, to = '/' }: { onClick?: () => void; to?: string | null }) {
  const versionMeta = CONSOLE_RELEASE_DATETIME
    ? `v${CONSOLE_VERSION} · оновлено ${CONSOLE_RELEASE_DATETIME}`
    : `v${CONSOLE_VERSION}`
  const tooltipLabel = to === null
    ? `Poli-Valko ${versionMeta} · Режим каси`
    : `Poli-Valko ${versionMeta} · На головну`
  const content = (
    <>
      <Image src="/mascot/poli-valka-poster.png" width={24} height={38} alt="" unoptimized />
      <span className="console-brand-word">Poli-Valko</span>
      <span className="console-brand-release">
        <span className="console-brand-version">v{CONSOLE_VERSION}</span>
        {CONSOLE_RELEASE_DATE ? <span className="console-brand-date">{CONSOLE_RELEASE_DATE}</span> : null}
      </span>
    </>
  )

  if (to === null) {
    return (
      <Tooltip label={tooltipLabel} openDelay={450} position="bottom">
        <span className="console-brand is-static" translate="no">
          {content}
        </span>
      </Tooltip>
    )
  }

  return (
    <Tooltip label={tooltipLabel} openDelay={450} position="bottom">
      <Link to={to} onClick={onClick} className="console-brand" aria-label="На головну консолі Poli-Valko" translate="no">
        {content}
      </Link>
    </Tooltip>
  )
}
