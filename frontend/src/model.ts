/** JSON names and units follow Database.cs and Monitoring.cs. */
export type Role = 'Viewer' | 'Operator' | 'Admin'
export type Kind = 'on' | 'warn' | 'critical' | 'off' | 'upstream' | 'hold' | 'error' | 'stale'
export type Limits = Partial<Record<
  'warn' | 'critical' | 'loss' | 'lossCritical' | 'misses' | 'timeout' | 'interval' | 'consecutive',
  number
>>
export type Info = Partial<Record<'type' | 'location' | 'description' | 'url' | 'notes' | 'asset', string>>

export interface Device {
  id: number
  ip: string
  name: string
  groups: number[]
  interval?: number
  paused?: boolean
  parent?: number
  limits?: Limits | null
  info?: Info | null
}

export interface Group {
  id: number
  name: string
  parent: number
  limits?: Limits | null
}

export interface Config {
  revision: number
  nextId: number
  interval: number
  keep: number
  limit: number
  devices: Device[]
  groups: Group[]
  limits?: Limits | null
  automaticBackups?: boolean | null
}

// Preserve explicit device cadence, group order and the server's legacy fallbacks.
// Zero is the wire representation of an inherited field.
export function effective(config: Config, device?: Partial<Device>): Required<Limits> {
  const layers: (Limits | null | undefined)[] = [device?.limits]
  for (const id of device?.groups ?? []) {
    const group = config.groups.find(g => g.id === id)
    layers.push(group?.limits)
    if (group?.parent) layers.push(config.groups.find(g => g.id === group.parent)?.limits)
  }
  layers.push(config.limits)
  const result = {
    warn: config.limit, critical: 0, loss: 5, lossCritical: 25, misses: 3,
    timeout: 2000, interval: config.interval, consecutive: 3,
  }
  for (const k of Object.keys(result) as (keyof Limits)[]) {
    result[k] = layers.find(layer => layer?.[k])?.[k] || result[k]
  }
  result.critical ||= 2 * result.warn
  result.interval = device?.interval || result.interval
  return result
}

export interface Bin {
  n: number
  l: number
  p: number
  skipped?: number
  unknown?: boolean
  errors: number
  sum: number
  peak: number | null
  low: number | null
  ts: number | null
}

export interface PolicyPoint {
  first: number
  at: number // UTC milliseconds
  revision: number
  limits: Required<Limits> | null
  source: string
  basis: string
}

export interface Metric {
  kind: Kind
  since: number // Server live uptime or downtime anchor in UTC seconds. Zero means unknown.
  checkErrors: number
  sent: number
  lost: number
  success: number
  min: number | null
  max: number | null
  minAt: number
  maxAt: number
  last: number
  value: number | null
  why: string
  upstream: string | null
  thresholds: PolicyPoint[]
  unverified: number
  criticalCount: number
  high: number
  avg: number | null
  jitter: number | null
  loss: number | null
  downSecs: number
  skip: number
  collisions: number
  unknown: boolean
  scheduled: number
  coverage: number | null
  tracking: {
    due: number
    started: number
    completed: number
    saved: number
    delayMs: number
    skipped: number
  } | null
  miss: number
  previous: number | null
  previousValue: number | null
  median: number | null
  p95: number | null
  bins: Bin[]
  adjustments: [number, number][] // UTC milliseconds, clock delta in milliseconds
}

export interface Snapshot {
  config: Config
  stats: Record<number, Metric>
  serverTime: number // UTC seconds
  user: string
  role: Role
  error?: string | null
}

export interface Series {
  m: Metric
  from: number
  to: number
  outageCount: number
  longestMs: number | null
  estimated: boolean
  truncated: boolean
  outages: { a: number, durationMs: number | null, uncertain: boolean, end: number }[]
}

export interface Incident {
  id: number
  a: number
  z: number | null
  why: string
  lost: number
  ended: number | null
  last: number
  upstream: string | null
  key: number
  startMs: number | null
  endMs: number | null
  durationMs: number
  uncertain: boolean
  legacyCount: boolean
}

export type HistoryRow = [
  seconds: number, latency: number | null, reason: string, sequence: string,
  fraction: string, result: string, policy: PolicyPoint,
]
