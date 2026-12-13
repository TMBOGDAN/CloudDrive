import { post, request } from '../../services/http'
import { useUi } from '../../stores/ui'
import type { Upload } from '../../types'

const sleep = (ms: number, signal?: AbortSignal) => new Promise<void>((resolve, reject) => {
  if (signal?.aborted) return reject(new DOMException('Aborted', 'AbortError'))
  const timer = setTimeout(resolve, ms)
  signal?.addEventListener('abort', () => { clearTimeout(timer); reject(new DOMException('Aborted', 'AbortError')) }, { once: true })
})
export async function uploadFile(file: File, parentId: string, userId: string, signal?: AbortSignal, target?: { id: string; revision: number }) {
  const fingerprint = `${userId}:${parentId}:${file.name}:${file.size}:${file.lastModified}:${target?.id ?? ''}`
  const stored = localStorage.getItem(`upload:${fingerprint}`)
  let session: Upload
  if (stored) {
    session = await request<Upload>(`/uploads/${stored}`).catch(() => null as unknown as Upload)
    if (!session || ['Aborted', 'Rejected', 'Conflict'].includes(session.state)) { localStorage.removeItem(`upload:${fingerprint}`); localStorage.removeItem(`intent:${fingerprint}`); session = null as unknown as Upload }
  } else session = null as unknown as Upload
  if (!session) {
    const intent = localStorage.getItem(`intent:${fingerprint}`) ?? crypto.randomUUID()
    localStorage.setItem(`intent:${fingerprint}`, intent)
    session = await post<Upload>('/uploads', { parentId, name: file.name, sizeBytes: file.size, targetFileId: target?.id, baseRevision: target?.revision }, { 'Idempotency-Key': intent })
    localStorage.setItem(`upload:${fingerprint}`, session.id)
  }
  const id = session.id
  const report = (percent: number, state: string, error?: string) => useUi.getState().transfer({ id, name: file.name, percent, state, error })
  const confirmed = new Set(session.confirmedParts.map(p => p.partNumber))
  const progress = new Map<number, number>()
  for (const p of session.confirmedParts) progress.set(p.partNumber, p.sizeBytes)
  const pending = Array.from({ length: session.partCount }, (_, i) => i + 1).filter(n => !confirmed.has(n))
  async function part(number: number) {
    const blob = file.slice((number - 1) * session.partSize, Math.min(number * session.partSize, file.size))
    for (let attempt = 0; attempt < 4; attempt++) {
      if (signal?.aborted) throw new DOMException('Aborted', 'AbortError')
      try {
        const [signed] = await post<{ url: string }[]>(`/uploads/${id}/part-urls`, { partNumbers: [number] })
        await new Promise<void>((resolve, reject) => {
          const xhr = new XMLHttpRequest(); xhr.open('PUT', signed.url)
          const abort = () => xhr.abort(); signal?.addEventListener('abort', abort, { once: true })
          const cleanup = () => signal?.removeEventListener('abort', abort)
          xhr.upload.onprogress = e => { progress.set(number, e.loaded); report(file.size ? Math.min(99, Math.round([...progress.values()].reduce((a, b) => a + b, 0) / file.size * 100)) : 100, 'Uploading') }
          xhr.onload = () => { cleanup(); xhr.status < 300 ? resolve() : reject(new Error(`Part upload failed (${xhr.status})`)) }
          xhr.onerror = () => { cleanup(); reject(new Error('Network interrupted')) }
          xhr.onabort = () => { cleanup(); reject(new DOMException('Aborted', 'AbortError')) }
          xhr.send(blob)
        }); return
      } catch (e) { if (signal?.aborted || attempt === 3) throw e; await sleep(1000 * 2 ** attempt, signal) }
    }
  }
  try {
    if (session.state === 'Uploading') {
      let next = 0
      await Promise.all(Array.from({ length: Math.min(4, pending.length) }, async () => { while (next < pending.length) await part(pending[next++]) }))
      await post(`/uploads/${id}/complete`)
    }
    report(100, 'Verifying')
    while (true) {
      if (signal?.aborted) throw new DOMException('Aborted', 'AbortError')
      const status = await request<Upload>(`/uploads/${id}`)
      if (status.state === 'Ready') { report(100, 'Ready'); localStorage.removeItem(`upload:${fingerprint}`); localStorage.removeItem(`intent:${fingerprint}`); return }
      if (['Aborted', 'Rejected', 'Conflict'].includes(status.state)) throw new Error(status.failureCode ?? 'Upload could not be published')
      await sleep(1500, signal)
    }
  } catch (e) {
    report(0, signal?.aborted ? 'Paused' : 'Failed', e instanceof Error ? e.message : 'Upload failed')
    throw e
  }
}
