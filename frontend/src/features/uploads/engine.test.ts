import { it, expect, vi, beforeEach } from 'vitest'
import { uploadFile } from './engine'
import { post, request } from '../../services/http'
vi.mock('../../services/http', () => ({ post: vi.fn(), request: vi.fn() }))
beforeEach(() => { localStorage.clear(); vi.clearAllMocks() })
it('does not reupload provider-confirmed parts after reselecting a file', async () => {
  const file = new File(['abcdefghijkl'], 'resume.bin', { lastModified: 1 })
  localStorage.setItem('upload:user:parent:resume.bin:12:1:', 'session')
  vi.mocked(request).mockResolvedValueOnce({ id: 'session', state: 'Uploading', partSize: 8, partCount: 2, confirmedParts: [{ partNumber: 1, sizeBytes: 8 }] }).mockResolvedValueOnce({ state: 'Ready' })
  vi.mocked(post).mockResolvedValueOnce([{ url: 'https://storage.invalid/part2' }]).mockResolvedValueOnce(undefined)
  const send = vi.fn()
  class Xhr {
    status = 200; upload = {}; onload?: () => void
    open = vi.fn(); send(blob: Blob) { send(blob.size); this.onload?.() }
  }
  vi.stubGlobal('XMLHttpRequest', Xhr)
  await uploadFile(file, 'parent', 'user')
  expect(send).toHaveBeenCalledExactlyOnceWith(4)
  expect(post).toHaveBeenCalledWith('/uploads/session/part-urls', { partNumbers: [2] })
  expect(localStorage.getItem('upload:user:parent:resume.bin:12:1:')).toBeNull()
  vi.unstubAllGlobals()
})
it('does not publish an aborted transfer', async () => {
  const controller = new AbortController(); controller.abort()
  vi.mocked(post).mockResolvedValueOnce({ id: 's', state: 'Uploading', partSize: 8, partCount: 1, confirmedParts: [] })
  await expect(uploadFile(new File(['abc'], 'x'), 'parent', 'user', controller.signal)).rejects.toThrow('Aborted')
  expect(post).not.toHaveBeenCalledWith('/uploads/s/complete')
})
