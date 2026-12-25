import { expect, it, vi } from 'vitest'
import { FIRST, RangeLoader, type FetchRange } from './rangeLoader'

const file = Uint8Array.from({ length: FIRST * 2 + 10 }, (_, i) => i % 251)

const server = (data = file) =>
  vi.fn<FetchRange>(async (from, to) => {
    const part = data.slice(from, to + 1)
    return new Response(part, { status: 206, headers: { 'Content-Range': `bytes ${from}-${from + part.length - 1}/${data.length}` } })
  })

it('reads the start, then only what is asked for', async () => {
  const fetchRange = server()
  const loader = new RangeLoader(fetchRange)
  const { length, first } = await loader.open()
  expect([length, first.length]).toEqual([file.length, FIRST])
  expect(await loader.read(FIRST * 2, file.length)).toEqual(file.slice(FIRST * 2))
  expect(fetchRange.mock.calls.map(([from, to]) => [from, to])).toEqual([[0, FIRST - 1], [FIRST * 2, file.length - 1]])
})

it('takes the whole file from a server without ranges', async () => {
  const { length, first } = await new RangeLoader(async () => new Response(file)).open()
  expect(length).toBe(file.length)
  expect(first).toEqual(file)
})

it('tries again after a failure, but not for ever', async () => {
  const fetchRange = server()
  const loader = new RangeLoader(fetchRange, 0)
  await loader.open()
  fetchRange.mockRejectedValueOnce(new Error('offline'))
  expect((await loader.read(0, 10)).length).toBe(10)
  fetchRange.mockRejectedValue(new Error('offline'))
  await expect(loader.read(0, 10)).rejects.toThrow('offline')
  expect(fetchRange).toHaveBeenCalledTimes(1 + 2 + 3)
})

it('does not mix two versions of a file', async () => {
  const fetchRange = server()
  const loader = new RangeLoader(fetchRange, 0)
  await loader.open()
  fetchRange.mockImplementation(server(file.slice(0, FIRST)))
  await expect(loader.read(0, 10)).rejects.toThrow('changed')
})

it('stops when closed', async () => {
  const fetchRange = server()
  const loader = new RangeLoader(fetchRange, 0)
  await loader.open()
  loader.close()
  fetchRange.mockRejectedValue(new DOMException('aborted', 'AbortError'))
  await expect(loader.read(0, 10)).rejects.toThrow('aborted')
  expect(fetchRange).toHaveBeenCalledTimes(2)
})
