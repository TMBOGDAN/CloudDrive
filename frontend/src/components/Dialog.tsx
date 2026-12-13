import { useEffect, useRef } from 'react'
import { X } from 'lucide-react'
export default function Dialog({ title, children, close }: { title: string; children: React.ReactNode; close(): void }) {
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(() => { ref.current?.showModal() }, [])
  return <dialog ref={ref} onCancel={e => { e.preventDefault(); close() }} onClick={e => { if (e.target === ref.current) close() }} aria-label={title}><div className="dialog-heading"><h2>{title}</h2><button className="icon-button" aria-label="Close dialog" onClick={close}><X size={20} /></button></div>{children}</dialog>
}
