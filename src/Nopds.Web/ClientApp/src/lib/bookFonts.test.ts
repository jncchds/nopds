import { afterEach, expect, it, vi } from 'vitest'

vi.mock('@fontsource-variable/literata/index.css?inline', () => ({ default: "@font-face{src:url(/assets/a.woff2) format('woff2')}@font-face{src:url('/assets/b.woff2')}" }))
vi.mock('@fontsource-variable/inter/index.css?inline', () => ({ default: '@font-face{src:url(/assets/c.woff2)}' }))
import { bookFont } from './bookFonts'

afterEach(() => vi.unstubAllGlobals())

it('passes the files on, once', async () => {
  let n = 0
  URL.createObjectURL = () => 'blob:' + ++n
  const fetched = vi.fn(async () => ({ ok: true, blob: async () => new Blob() }))
  vi.stubGlobal('fetch', fetched)
  expect(await bookFont('serif')).toBe('@font-face{src:url("blob:1") format(\'woff2\')}@font-face{src:url("blob:2")}')
  await bookFont('serif')
  expect(fetched).toHaveBeenCalledTimes(2)
})

it('tries again after a failure', async () => {
  vi.stubGlobal('fetch', async () => { throw new Error('offline') })
  await expect(bookFont('sans')).rejects.toThrow('offline')
  URL.createObjectURL = () => 'blob:x'
  vi.stubGlobal('fetch', async () => ({ ok: true, blob: async () => new Blob() }))
  expect(await bookFont('sans')).toContain('blob:x')
})
