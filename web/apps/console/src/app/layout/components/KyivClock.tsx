import { Tooltip } from '@mantine/core'
import { useEffect, useState } from 'react'

const zone = { timeZone: 'Europe/Kyiv' }
const fullDate = new Intl.DateTimeFormat('uk-UA', { ...zone, weekday: 'long', day: 'numeric', month: 'long' })
const shortDate = new Intl.DateTimeFormat('uk-UA', { ...zone, day: 'numeric', month: 'short' })
const time = new Intl.DateTimeFormat('uk-UA', { ...zone, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })

export function KyivClock() {
  const [now, setNow] = useState<Date | null>(null)
  useEffect(() => {
    let timer: ReturnType<typeof setTimeout>
    function tick() {
      const instant = new Date()
      setNow(instant)
      timer = setTimeout(tick, 60_000 - (instant.getTime() % 60_000))
    }
    tick()
    return () => clearTimeout(timer)
  }, [])

  const tooltip = now ? `${fullDate.format(now)}, ${time.format(now)} (Київ)` : 'Київський час'

  return (
    <Tooltip label={tooltip} openDelay={350} position="bottom">
      <time className="console-clock" dateTime={now?.toISOString()}>
        {now ? <span className="console-clock-date">{shortDate.format(now)}</span> : null}
        <strong className="console-clock-time">{now ? time.format(now) : '—'}</strong>
      </time>
    </Tooltip>
  )
}
