import { Folder, FileImage, FileText, FileArchive, File } from 'lucide-react'
import type { Entry } from '../../types'
export default function EntryIcon({ entry, large = false }: { entry: Pick<Entry, 'kind' | 'name' | 'mediaType'>; large?: boolean }) {
  const extension = entry.name.split('.').pop()?.toLowerCase()
  const Icon = entry.kind === 'Folder' ? Folder : entry.mediaType?.startsWith('image/') || ['png', 'jpg', 'jpeg', 'webp'].includes(extension ?? '') ? FileImage : ['zip', 'gz', '7z'].includes(extension ?? '') ? FileArchive : ['pdf', 'doc', 'docx', 'txt'].includes(extension ?? '') ? FileText : File
  const color = entry.kind === 'Folder' ? 'folder' : Icon === FileImage ? 'image' : Icon === FileText ? 'document' : 'generic'
  return <span className={`entry-icon ${color} ${large ? 'large' : ''}`}><Icon size={large ? 34 : 21} strokeWidth={1.6} fill={entry.kind === 'Folder' ? 'currentColor' : 'none'} /></span>
}
