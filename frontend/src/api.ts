import { useCallback, useRef, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { effective } from './model.ts'
import type { Config, Metric, Snapshot } from './model.ts'

export class ApiError extends Error {
  readonly status: number
  constructor(message: string, status: number) {
    super(message)
    this.status = status
  }
}

function resetSession() {
  // A changed cookie can invalidate every open form, query and user preference.
  document.body.inert = true
  location.reload()
}

export async function api<T>(path: string, data?: unknown, signal?: AbortSignal): Promise<T> {
  const options: RequestInit = {
    cache: 'no-store', credentials: 'same-origin', mode: 'same-origin', redirect: 'error', signal,
  }
  if (data !== undefined) {
    options.method = 'POST'
    options.headers = { 'Content-Type': 'application/json', 'X-PingDesk': '1' }
    options.body = JSON.stringify(data)
  }
  const response = await fetch('/api/' + path, options)
  signal?.throwIfAborted()
  if (response.status === 401) {
    resetSession()
    throw new ApiError('Session ended', 401)
  }
  if (!response.ok) {
    const body = await response.json().catch(() => null)
    signal?.throwIfAborted()
    throw new ApiError(body?.error || 'Request failed (' + response.status + ')', response.status)
  }
  const result = await response.json()
  signal?.throwIfAborted()
  return result
}

export async function readSnapshot(previous?: Snapshot, signal?: AbortSignal): Promise<Snapshot> {
  const deadline = new AbortController()
  const timeout = setTimeout(() => deadline.abort(new Error('Live update timed out')), 30_000)
  const combined = signal ? AbortSignal.any([signal, deadline.signal]) : deadline.signal
  try {
    const next = await api<Snapshot>('state', undefined, combined)
    if (previous && (previous.user !== next.user || previous.role !== next.role)) {
      resetSession()
      throw new ApiError('Session changed', 401)
    }
    return next
  } finally {
    clearTimeout(timeout)
  }
}

// Match the server's record defaults without discarding group priority or device order.
function configKey(config: Config) {
  return JSON.stringify({ ...config, automaticBackups: config.automaticBackups ?? true }, (k, v) => {
    if (k === 'revision' || k === 'nextId') return undefined
    if (!v || typeof v !== 'object' || Array.isArray(v)) return v
    return Object.fromEntries(Object.keys(v).sort().filter(key => v[key]).map(key => [key, v[key]]))
  })
}

export class SaveUnknown extends Error {
  constructor() {
    super('Save status unknown. Reload before editing.')
  }
}

// On an ambiguous result, read once. Only the very next revision with exactly the
// submitted values confirms the save. An explicit conflict can never confirm it.
export async function submitConfig(old: Snapshot, next: Config, publish: (s: Snapshot) => void) {
  if (old.role === 'Viewer') throw new ApiError('Read-only account', 403)
  const conflict = 'Configuration changed. Review the latest settings before editing again.'
  if (next.revision !== old.config.revision) throw new ApiError(conflict, 409)
  const desired = configKey(next)
  if (desired === configKey(old.config)) return old.config

  let saved: Config
  try {
    saved = await api<Config>('config', next, AbortSignal.timeout(30_000))
    if (saved.revision !== old.config.revision + 1 || !Array.isArray(saved.devices)) {
      throw new Error('Unexpected save response')
    }
  } catch (e) {
    const status = e instanceof ApiError ? e.status : undefined
    if (status && status < 500 && status !== 408 && status !== 409) throw e
    let fresh: Snapshot
    try {
      fresh = await readSnapshot(old)
    } catch {
      throw new SaveUnknown()
    }
    publish(fresh)
    if (status !== 409 && fresh.config.revision === old.config.revision) {
      throw new Error('Save not confirmed. Check the connection and review the configuration.')
    }
    if (status === 409 || fresh.config.revision !== old.config.revision + 1 || configKey(fresh.config) !== desired) {
      throw new ApiError(conflict, 409)
    }
    return fresh.config
  }

  // Never carry a current reading or active scheduler across a pause boundary.
  const stats: Snapshot['stats'] = {}
  const previous = new Map(old.config.devices.map(d => [d.id, d]))
  for (const device of saved.devices) {
    const before = previous.get(device.id)
    const metric = old.stats[device.id]
    stats[device.id] = before && metric && !!before.paused === !!device.paused
      ? metric : pending(metric)
  }
  publish({ ...old, config: saved, stats })
  return saved
}

function pending(rolling?: Metric): Metric {
  return {
    sent: 0, lost: 0, success: 0, checkErrors: 0, bins: [], adjustments: [], thresholds: [],
    min: null, minAt: 0, max: null, maxAt: 0, avg: null, jitter: null, loss: null,
    median: null, p95: null, skip: 0, collisions: 0, scheduled: 0, coverage: null,
    unknown: false, unverified: 0, high: 0, criticalCount: 0, downSecs: 0, ...rolling,
    kind: 'hold', since: 0, miss: 0, value: null, last: 0, why: '', upstream: null,
    previous: null, previousValue: null, tracking: null,
  }
}

export function pollDelay(config?: Config) {
  if (!config) return 5000
  let seconds = Math.min(config.interval, 5)
  for (const d of config.devices) {
    if (seconds === 1) break
    seconds = Math.min(seconds, d.interval || effective(config, d).interval)
  }
  return Math.max(1, seconds) * 1000
}

export const stateKey = ['pingdesk', 'state'] as const

export function useMonitor(enabled = true) {
  const client = useQueryClient()
  const [saving, setSaving] = useState(false)
  const [locked, setLocked] = useState(false)
  const blocked = useRef(false)
  const monitor = useQuery({
    queryKey: stateKey,
    queryFn: ({ signal }) => readSnapshot(client.getQueryData<Snapshot>(stateKey), signal),
    enabled: enabled && !saving && !locked,
    retry: false,
    gcTime: 0,
    networkMode: 'always',
    refetchInterval: query => pollDelay(query.state.data?.config),
    refetchIntervalInBackground: false,
    refetchOnWindowFocus: true,
    refetchOnReconnect: false,
  })
  const refresh = useCallback(() => {
    if (enabled && !blocked.current) void monitor.refetch({ cancelRefetch: false })
  }, [enabled, monitor.refetch])

  const save = useCallback(async (next: Config) => {
    const cached = client.getQueryState<Snapshot>(stateKey)
    // A configuration acknowledgement updates the cache and clears its query
    // error. Only a successful state read can restore current readings.
    const old = cached?.data && cached.error ? { ...cached.data, error: cached.error.message } : cached?.data
    if (!enabled || !old || blocked.current) throw new Error('Editing unavailable.')
    blocked.current = true
    setSaving(true)
    let unknown = false
    try {
      // Retire a poll before the POST so its reply cannot replace the acknowledgement.
      await client.cancelQueries({ queryKey: stateKey, exact: true })
      return await submitConfig(old, next, fresh => client.setQueryData(stateKey, fresh))
    } catch (e) {
      unknown = e instanceof SaveUnknown
      if (unknown) setLocked(true)
      throw e
    } finally {
      blocked.current = unknown
      setSaving(false)
    }
  }, [client, enabled])

  return {
    snapshot: enabled ? monitor.data : undefined,
    lastRefresh: Math.max(monitor.dataUpdatedAt, monitor.errorUpdatedAt),
    error: locked ? new SaveUnknown().message : monitor.error?.message || monitor.data?.error || '',
    refresh, saving, locked, save,
  }
}
