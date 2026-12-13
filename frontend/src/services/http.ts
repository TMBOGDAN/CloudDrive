let accessToken: string | null = null
let refreshing: Promise<boolean> | null = null
export const token = () => accessToken
export const setToken = (value: string | null) => { accessToken = value }
export class ApiError extends Error { constructor(public status: number, public code: string, message: string) { super(message) } }
export async function csrf(authenticated = false) {
  const headers: Record<string, string> = {}
  if (authenticated && accessToken) headers.Authorization = `Bearer ${accessToken}`
  const response = await fetch('/api/v1/auth/csrf', { credentials: 'include', headers })
  if (!response.ok) throw new Error('Unable to initialize the session. Check the API connection.')
  return (await response.json()).token as string
}
export async function refresh() {
  if (!refreshing) refreshing = (async () => {
    try {
      const response = await fetch('/api/v1/auth/refresh', { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': await csrf() } })
      if (!response.ok) { accessToken = null; return false }
      accessToken = (await response.json()).accessToken; return true
    } catch { accessToken = null; return false }
  })().finally(() => { refreshing = null })
  return refreshing
}
export async function request<T>(path: string, init: RequestInit = {}, retry = true): Promise<T> {
  const headers = new Headers(init.headers)
  if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`)
  if (init.body && !(init.body instanceof Blob)) headers.set('Content-Type', 'application/json')
  const response = await fetch(`/api/v1${path}`, { ...init, headers, credentials: 'include' })
  if (response.status === 401 && retry && !path.startsWith('/auth/') && await refresh()) return request<T>(path, init, false)
  if (!response.ok) {
    const error = await response.json().catch(() => ({}))
    throw new ApiError(response.status, error.code ?? 'request_failed', error.detail ?? `Request failed (${response.status})`)
  }
  if (response.status === 204 || response.status === 202 && response.headers.get('Content-Length') === '0') return undefined as T
  const text = await response.text()
  return (text ? JSON.parse(text) : undefined) as T
}
export const post = <T>(path: string, body?: unknown, headers?: Record<string, string>) => request<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body), headers })
export async function authenticate(path: 'login' | 'register', body: unknown) {
  const response = await post<{ accessToken?: string }>(`/auth/${path}`, body, { 'X-CSRF-TOKEN': await csrf() })
  if (response?.accessToken) accessToken = response.accessToken
}
export async function download(path: string, name: string, extra?: Record<string, string>) {
  const picker = (window as unknown as { showSaveFilePicker?: (o: unknown) => Promise<{ createWritable(): Promise<WritableStream> }> }).showSaveFilePicker
  // Open the picker while the originating click still has browser user activation.
  const handle = picker ? await picker({ suggestedName: name }) : null
  const headers: Record<string, string> = { ...extra }; if (accessToken) headers.Authorization = `Bearer ${accessToken}`
  let response = await fetch(`/api/v1${path}`, { headers })
  if (response.status === 401 && await refresh()) { headers.Authorization = `Bearer ${accessToken}`; response = await fetch(`/api/v1${path}`, { headers }) }
  if (!response.ok) throw new Error('The download is unavailable or your access has changed.')
  // File System Access API streams large downloads to disk where supported.
  if (handle && response.body) { const writer = await handle.createWritable(); await response.body.pipeTo(writer); return }
  if (Number(response.headers.get('Content-Length') ?? 0) > 256 * 1024 * 1024) { await response.body?.cancel(); throw new Error('For large downloads use a browser with streaming Save File support (Chrome or Edge).') }
  const url = URL.createObjectURL(await response.blob()); const a = document.createElement('a'); a.href = url; a.download = name; a.click(); setTimeout(() => URL.revokeObjectURL(url), 10000)
}
