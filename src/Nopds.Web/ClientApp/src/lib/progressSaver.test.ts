import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ProgressSaver, type SaveRequest, type SaveResult } from './progressSaver'

const at = (progress: number) => ({ location: `cfi-${progress}`, progress, finished: false })
const saved = (r: SaveRequest, updatedAt: string): SaveResult => ({ saved: true, current: { bookId: 1, progress: r.progress, finished: false, updatedAt } })

describe('ProgressSaver', () => {
  beforeEach(() => void vi.useFakeTimers())
  afterEach(() => void vi.useRealTimers())

  function setup(base?: string) {
    let n = 0
    const send = vi.fn(async (r: SaveRequest, _closing: boolean) => saved(r, `t${++n}`))
    const onConflict = vi.fn()
    return { send, onConflict, saver: new ProgressSaver({ send, onConflict, base }) }
  }

  it('saves nothing until the reader moves, not even on close', async () => {
    const { saver, send } = setup('t0')
    await saver.flush(true)
    await vi.advanceTimersByTimeAsync(60_000)
    expect(send).not.toHaveBeenCalled()
  })

  it('saves the last position once the reader rests, and builds on its own saves', async () => {
    const { saver, send } = setup('t0')
    saver.moved(at(0.1))
    await vi.advanceTimersByTimeAsync(1000)
    saver.moved(at(0.2))
    await vi.advanceTimersByTimeAsync(1500)
    expect(send).toHaveBeenCalledTimes(1)
    expect(send.mock.calls[0]).toMatchObject([{ progress: 0.2, base: 't0' }, false])
    saver.moved(at(0.3))
    await vi.advanceTimersByTimeAsync(1500)
    expect(send.mock.calls[1][0]).toMatchObject({ progress: 0.3, base: 't1', session: send.mock.calls[0][0].session })
  })

  it('sends at once on close, even with a request under way', async () => {
    const { saver, send } = setup()
    send.mockImplementationOnce(() => new Promise(() => {}))
    saver.moved(at(0.1))
    await vi.advanceTimersByTimeAsync(1500)
    saver.moved(at(0.2))
    void saver.flush(true)
    expect(send).toHaveBeenCalledTimes(2)
    expect(send.mock.calls[1]).toMatchObject([{ progress: 0.2 }, true])
  })

  it('tries again after a failure, unless the server refused', async () => {
    const { saver, send } = setup()
    send.mockRejectedValueOnce(new TypeError('offline'))
    saver.moved(at(0.1))
    await vi.advanceTimersByTimeAsync(1500)
    await vi.advanceTimersByTimeAsync(10_000)
    expect(send).toHaveBeenCalledTimes(2)
    send.mockRejectedValueOnce({ retry: false })
    saver.moved(at(0.2))
    await vi.advanceTimersByTimeAsync(60_000)
    expect(send).toHaveBeenCalledTimes(3)
  })

  it('tells how long ago the page was turned', async () => {
    const { saver, send } = setup()
    send.mockRejectedValueOnce(new TypeError('offline'))
    saver.moved(at(0.1))
    await vi.advanceTimersByTimeAsync(11_500)
    expect(send.mock.calls.map(([r]) => r.age)).toEqual([1500, 11_500])
  })

  async function conflicted() {
    const s = setup('t0')
    const newer = { bookId: 1, progress: 0.8, finished: false, updatedAt: 't9' }
    s.send.mockResolvedValueOnce({ saved: false, current: newer })
    s.saver.moved(at(0.1))
    await vi.advanceTimersByTimeAsync(1500)
    expect(s.onConflict).toHaveBeenCalledExactlyOnceWith(newer)
    s.saver.moved(at(0.2))
    await vi.advanceTimersByTimeAsync(60_000)
    await s.saver.flush(true)
    expect(s.send).toHaveBeenCalledTimes(1)
    return s
  }

  it('stops at a newer position until the user stays here', async () => {
    const { saver, send } = await conflicted()
    await saver.keep()
    expect(send.mock.calls[1][0]).toMatchObject({ progress: 0.2, base: 't9' })
  })

  it('forgets its own position when the user goes to the newer one', async () => {
    const { saver, send } = await conflicted()
    saver.accept()
    await saver.flush(true)
    expect(send).toHaveBeenCalledTimes(1)
    saver.moved(at(0.81))
    await saver.flush()
    expect(send.mock.calls[1][0]).toMatchObject({ progress: 0.81, base: 't9' })
  })
})
