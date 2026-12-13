import { render, screen, fireEvent } from '@testing-library/react'
import { it, expect, vi } from 'vitest'
import Dialog from './Dialog'
it('provides a named modal and an accessible close action', () => {
  HTMLDialogElement.prototype.showModal = vi.fn(function (this: HTMLDialogElement) { this.setAttribute('open', '') })
  const close = vi.fn()
  render(<Dialog title="Share project" close={close}><p>Choose recipients</p></Dialog>)
  expect(screen.getByText('Choose recipients')).toBeInTheDocument()
  fireEvent.click(screen.getByRole('button', { name: 'Close dialog' }))
  expect(close).toHaveBeenCalledOnce()
})
