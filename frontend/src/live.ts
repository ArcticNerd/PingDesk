import type { Metric } from './model.ts'

export function liveTiming(metric: Metric | undefined, serverTime: number): string {
  if (!metric) return ''
  const { kind, since, last, value } = metric
  const up = kind === 'on' || kind === 'warn' || kind === 'critical'
  const down = kind === 'off' || kind === 'upstream'
  const lost = (up || kind === 'hold') && last > 0 && value === null ? 'Last ping lost' : ''
  if ((!up && !down) || !(since > 0)) return lost

  // Compute elapsed time from the same server snapshot as the anchor.
  const elapsed = serverTime - since
  const duration = Number.isFinite(elapsed) && elapsed >= 0 ? formatElapsed(elapsed) : ''
  const uptime = (up ? 'Up' : 'Down') + (duration ? ' ' + duration : '')
  return lost ? lost + ' · ' + uptime : uptime
}

function formatElapsed(seconds: number) {
  const minutes = Math.floor(seconds / 60)
  if (minutes >= 60) return Math.floor(minutes / 60) + 'h ' + minutes % 60 + 'm'
  if (minutes) return minutes + 'm'
  return seconds + 's'
}
