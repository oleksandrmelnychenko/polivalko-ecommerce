const kyivTime = new Intl.DateTimeFormat('uk-UA', { hour: '2-digit', minute: '2-digit', timeZone: 'Europe/Kyiv' })
const kyivDate = new Intl.DateTimeFormat('uk-UA', { day: '2-digit', month: '2-digit', year: 'numeric', timeZone: 'Europe/Kyiv' })

export function moment(iso: string): { day: string; time: string } {
  const date = new Date(iso)
  return { day: kyivDate.format(date), time: kyivTime.format(date) }
}

export function shortWhen(iso: string | null | undefined): string {
  if (!iso) return 'немає'
  const { day, time } = moment(iso)
  return `${day} ${time}`
}
