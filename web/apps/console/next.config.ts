import fs from 'node:fs'
import path from 'node:path'
import type { NextConfig } from 'next'
import { PHASE_DEVELOPMENT_SERVER } from 'next/constants'

const workspaceRoot = path.join(__dirname, '../..')

type ConsoleReleaseMeta = {
  version: string
  releasedAt?: string
}

function readReleaseMeta(): { version: string; date: string; dateTime: string } {
  const raw = JSON.parse(fs.readFileSync(path.join(__dirname, 'release.json'), 'utf8')) as ConsoleReleaseMeta
  const version = (process.env.CONSOLE_VERSION ?? raw.version ?? '1.0.0').trim()

  const builtAt = process.env.CONSOLE_RELEASED_AT ? new Date(process.env.CONSOLE_RELEASED_AT) : new Date()
  const instant = Number.isNaN(builtAt.getTime()) ? new Date() : builtAt
  const parts = new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Europe/Kyiv',
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
  }).formatToParts(instant)

  const pick = (type: Intl.DateTimeFormatPartTypes) => parts.find((p) => p.type === type)?.value ?? ''
  const date = `${pick('day')}.${pick('month')}.${pick('year')}`
  const dateTime = `${date}, ${pick('hour')}:${pick('minute')}`

  return { version, date, dateTime }
}

export default function consoleConfig(phase: string): NextConfig {
  const release = readReleaseMeta()
  return {
    output: phase === PHASE_DEVELOPMENT_SERVER ? undefined : 'export',
    turbopack: { root: workspaceRoot },
    transpilePackages: ['@polivalko/shared'],
    experimental: {
      optimizePackageImports: ['@mantine/core', '@mantine/dates', '@mantine/hooks', '@mantine/notifications', '@tabler/icons-react'],
    },
    env: {
      SITE_URL: process.env.SITE_URL ?? 'http://localhost:8080',
      NEXT_PUBLIC_CONSOLE_VERSION: release.version,
      NEXT_PUBLIC_CONSOLE_RELEASE_DATE: release.date,
      NEXT_PUBLIC_CONSOLE_RELEASE_DATETIME: release.dateTime,
    },
    poweredByHeader: false,
  }
}
