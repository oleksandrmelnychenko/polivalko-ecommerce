import { Tooltip } from '@mantine/core'
import Image from 'next/image'
import { Link } from 'react-router-dom'

export function ConsoleBrand({ onClick, to = '/' }: { onClick?: () => void; to?: string | null }) {
  const tooltipLabel = to === null ? 'Poli-Valko · Режим каси' : 'Poli-Valko · На головну'
  const content = (
    <>
      <Image src="/mascot/poli-valka-poster.png" width={24} height={38} alt="" unoptimized />
      <span className="console-brand-word">Poli-Valko</span>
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
