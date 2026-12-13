import { useState, useEffect } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Copy, Link2, Download, History, Shield } from 'lucide-react'
import Dialog from '../../components/Dialog'
import { post, request, token, download } from '../../services/http'
import { bytes, date } from '../../utils/format'
import type { Entry, Version } from '../../types'

export function ShareDialog({ entry, close }: { entry: Entry; close(): void }) {
  const qc = useQueryClient(); const [grantEmail, setGrantEmail] = useState(''); const [editor, setEditor] = useState(false)
  const [visibility, setVisibility] = useState('Public'); const [days, setDays] = useState('7'); const [emails, setEmails] = useState('')
  const [link, setLink] = useState(''); const [error, setError] = useState(''); const [busy, setBusy] = useState(false)
  const links = useQuery({ queryKey: ['shares', entry.id], queryFn: () => request<{ id: string; private: boolean; expiresAt: string | null; revokedAt: string | null }[]>(`/entries/${entry.id}/share-links`) })
  const grants = useQuery({ queryKey: ['grants', entry.id], queryFn: () => request<{ userId: string; displayName: string; editor: boolean }[]>(`/entries/${entry.id}/grants`) })
  return <Dialog title={`Share “${entry.name}”`} close={close}><p className="muted">Give people read-only access. You can revoke any link at any time.</p><form onSubmit={async e => { e.preventDefault(); setBusy(true); setError(''); try { const recipients: string[] = []; if (visibility === 'Private') for (const email of emails.split(',').map(x => x.trim()).filter(Boolean)) { const user = await post<{ id: string }>(`/entries/${entry.id}/recipient-resolution`, { email }); recipients.push(user.id) } const result = await post<{ token: string }>(`/entries/${entry.id}/share-links`, { private: visibility === 'Private', expiresAt: days ? new Date(Date.now() + Number(days) * 86400000).toISOString() : null, recipients }); setLink(`${location.origin}/s/#${result.token}`); void links.refetch() } catch (e) { setError((e as Error).message) } finally { setBusy(false) } }}>
    <label>Who can access<select value={visibility} onChange={e => setVisibility(e.target.value)}><option>Public</option><option>Private</option></select></label>
    {visibility === 'Private' && <label>Recipient email addresses<input required value={emails} onChange={e => setEmails(e.target.value)} placeholder="colleague@example.com" /><small className="muted">Existing accounts only. Separate addresses with commas.</small></label>}
    <label>Link expires<select value={days} onChange={e => setDays(e.target.value)}><option value="1">In 24 hours</option><option value="7">In 7 days</option><option value="30">In 30 days</option><option value="">Never</option></select></label>
    {error && <p role="alert" className="error-box">{error}</p>}<button disabled={busy} className="primary"><Link2 size={16} />{busy ? 'Creating…' : 'Create link'}</button>
  </form>{link && <div className="copy-link"><input aria-label="Share link" readOnly value={link} /><button className="icon-button" aria-label="Copy link" onClick={() => void navigator.clipboard.writeText(link)}><Copy size={18} /></button></div>}
    <h3>Existing links</h3>{links.data?.filter(x => !x.revokedAt).map(l => <div key={l.id} className="detail-row"><span><Shield size={14} /> {l.private ? 'Private' : 'Public'} · {l.expiresAt ? date(l.expiresAt) : 'No expiry'}</span><button className="text-button danger" onClick={async () => { try { await request(`/share-links/${l.id}`, { method: 'DELETE' }); void links.refetch() } catch (e) { setError((e as Error).message) } }}>Revoke</button></div>)}
    <hr /><h3>People with access</h3><form onSubmit={async e => { e.preventDefault(); setBusy(true); setError(''); try {
      const recipient = await post<{ id: string }>(`/entries/${entry.id}/recipient-resolution`, { email: grantEmail })
      const current = await request<Entry>(`/entries/${entry.id}`)
      await request(`/entries/${entry.id}/grants/${recipient.id}`, { method: 'PUT', headers: { 'If-Match': `"${current.revision}"` }, body: JSON.stringify({ editor, inherit: true }) })
      setGrantEmail(''); await qc.invalidateQueries()
    } catch (e) { setError((e as Error).message) } finally { setBusy(false) } }}>
      <label>Email address<input required type="email" value={grantEmail} onChange={e => setGrantEmail(e.target.value)} placeholder="colleague@example.com" /></label>
      <label>Permission<select value={editor ? 'Editor' : 'Viewer'} onChange={e => setEditor(e.target.value === 'Editor')}><option>Viewer</option><option>Editor</option></select></label>
      <button className="secondary" disabled={busy}>Give access</button>
    </form>{grants.data?.map(g => <div className="detail-row" key={g.userId}><span>{g.displayName} · {g.editor ? 'Editor' : 'Viewer'}</span><button className="text-button danger" onClick={async () => { try {
      const current = await request<Entry>(`/entries/${entry.id}`)
      await request(`/entries/${entry.id}/grants/${g.userId}`, { method: 'DELETE', headers: { 'If-Match': `"${current.revision}"` } }); await qc.invalidateQueries()
    } catch (e) { setError((e as Error).message) } }}>Remove</button></div>)}
  </Dialog>
}
export function VersionDialog({ entry, close }: { entry: Entry; close(): void }) {
  const qc = useQueryClient(); const [error, setError] = useState('')
  const versions = useQuery({ queryKey: ['versions', entry.id], queryFn: () => request<Version[]>(`/files/${entry.id}/versions`) })
  return <Dialog title="Version history" close={close}><p className="muted">{entry.name}. Restoring creates a new version and consumes its logical size.</p>{versions.isPending && <p>Loading history…</p>}{versions.error && <p role="alert">{versions.error.message}</p>}{error && <p role="alert" className="error-box">{error}</p>}{versions.data?.map(v => <div className="version-row" key={v.id}><History size={19} /><div><strong>Version {v.number} {v.isCurrent && <span className="badge">Current</span>}</strong><small>{date(v.createdAt)} · {bytes(v.sizeBytes)}</small></div><button className="icon-button" aria-label={`Download version ${v.number}`} onClick={() => download(`/files/${entry.id}/versions/${v.id}/content`, entry.name).catch(e => setError(e.message))}><Download size={17} /></button>{!v.isCurrent && <button className="text-button" onClick={async () => { try { await post(`/files/${entry.id}/versions/${v.id}/restore`, {}, { 'If-Match': `"${entry.revision}"` }); await qc.invalidateQueries(); close() } catch (e) { setError((e as Error).message) } }}>Restore</button>}</div>)}</Dialog>
}
export function PreviewDialog({ entry, close }: { entry: Entry; close(): void }) {
  const [url, setUrl] = useState(''); const [error, setError] = useState('')
  const supported = ['image/png', 'image/jpeg'].includes(entry.mediaType ?? '') && (entry.sizeBytes ?? 0) <= 20 * 1024 * 1024
  useEffect(() => {
    if (!supported) return
    const abort = new AbortController(); let objectUrl = ''
    fetch(`/api/v1/files/${entry.id}/content`, { headers: { Authorization: `Bearer ${token()}` }, signal: abort.signal })
      .then(async r => { if (!r.ok) throw new Error('Preview unavailable'); return r.blob() }).then(blob => { objectUrl = URL.createObjectURL(blob); setUrl(objectUrl) }).catch(e => { if (!abort.signal.aborted) setError(e.message) })
    return () => { abort.abort(); URL.revokeObjectURL(objectUrl) }
  }, [entry.id, supported])
  return <Dialog title={entry.name} close={close}>{supported ? url ? <img className="preview-image" src={url} alt={entry.name} /> : <p>{error || 'Loading preview…'}</p> : <div className="empty compact"><Download size={32} /><h3>No preview available</h3><p className="muted">Download this file to open it in your preferred app.</p></div>}<div className="dialog-footer"><span className="muted">{bytes(entry.sizeBytes)}</span><button className="primary" onClick={() => download(`/files/${entry.id}/content`, entry.name).catch(e => setError(e.message))}><Download size={16} /> Download</button></div>{error && <p role="alert">{error}</p>}</Dialog>
}
