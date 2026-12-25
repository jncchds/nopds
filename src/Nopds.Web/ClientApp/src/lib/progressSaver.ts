import type { Progress } from '../api/types'

export interface ReaderPosition {
  location: string
  progress: number
  finished: boolean
  /** The same place for KOReader, when it can be expressed. */
  koreaderPosition?: string
}

export interface SaveRequest extends ReaderPosition {
  session: string
  /** `updatedAt` of the position this reader last knew. */
  base?: string
  /** Milliseconds since the page was turned: a late save must not undo a status chosen meanwhile. */
  age: number
}

/** `saved: false` means another reader has moved on; `current` is its position. */
export interface SaveResult { saved: boolean; current: Progress }

interface Options {
  /** Rejects with `retry: false` in the error when trying again is pointless. */
  send(request: SaveRequest, closing: boolean): Promise<SaveResult>
  onConflict(current: Progress): void
  base?: string
  delay?: number
  retryDelay?: number
}

/**
 * Saves the reader's position a moment after it stops moving, and at once when the reader closes.
 * Only `moved()` leads to a save, so opening a book never does. When another reader has saved a newer position
 * the save is refused and nothing more is sent until the user picks one (`keep()` or `accept()`).
 */
export class ProgressSaver {
  private readonly session = crypto.getRandomValues(new Uint32Array(4)).join('-')
  private readonly options: Options
  private base?: string
  private pending?: ReaderPosition
  /** When the pending position was reached. */
  private movedAt = 0
  private conflict?: Progress
  private sending?: Promise<void>
  private timer?: ReturnType<typeof setTimeout>

  constructor(options: Options) {
    this.options = options
    this.base = options.base
  }

  moved(position: ReaderPosition) {
    this.pending = position
    this.movedAt = Date.now()
    if (!this.conflict) this.schedule(this.options.delay ?? 1500)
  }

  /** Sends the pending position. `closing` does not wait for a request under way: there may be no later. */
  async flush(closing = false): Promise<void> {
    clearTimeout(this.timer)
    if (this.sending && !closing) await this.sending
    if (!this.pending || this.conflict) return this.sending
    const position = this.pending
    this.pending = undefined
    const sending = this.send(position, this.movedAt, closing).finally(() => {
      if (this.sending === sending) this.sending = undefined
    })
    this.sending = sending
    return sending
  }

  /** The user stays here: this position replaces the newer one. */
  keep() {
    this.movedAt = Date.now()
    this.base = this.conflict?.updatedAt ?? this.base
    this.conflict = undefined
    return this.flush()
  }

  /** The user goes to the newer position. */
  accept() {
    this.base = this.conflict?.updatedAt ?? this.base
    this.conflict = undefined
    this.pending = undefined
  }

  private schedule(delay: number) {
    clearTimeout(this.timer)
    this.timer = setTimeout(() => void this.flush(), delay)
  }

  private async send(position: ReaderPosition, movedAt: number, closing: boolean) {
    try {
      const { saved, current } = await this.options.send({ ...position, session: this.session, base: this.base, age: Math.max(0, Date.now() - movedAt) }, closing)
      if (saved) {
        this.base = current.updatedAt
      } else if (!this.conflict) {
        this.pending ??= position
        this.conflict = current
        clearTimeout(this.timer)
        this.options.onConflict(current)
      }
    } catch (e) {
      if ((e as { retry?: boolean } | undefined)?.retry === false || this.pending) return
      this.pending = position
      this.schedule(this.options.retryDelay ?? 10_000)
    }
  }
}
