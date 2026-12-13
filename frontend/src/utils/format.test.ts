import { describe, it, expect } from 'vitest'
import { bytes } from './format'
describe('storage presentation', () => {
  it('distinguishes unknown and empty sizes', () => { expect(bytes(null)).toBe('—'); expect(bytes(0)).toBe('0 B') })
  it('uses binary units at large file boundaries', () => { expect(bytes(12 * 1024 ** 3)).toBe('12.0 GiB'); expect(bytes(1024 ** 4)).toBe('1.0 TiB') })
})
