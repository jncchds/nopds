/** Fetches bytes `from`..`to` (inclusive) of a file; rejects on any answer but success. */
export type FetchRange = (from: number, to: number, signal: AbortSignal) => Promise<Response>

/** Bytes in the first request: enough for the start of most files. */
export const FIRST = 256 * 1024

/**
 * The unit pdf.js loads the rest in; neighbours are asked for together. Small, because opening a file reads the
 * objects of all its top-level pages, which in scanned books lie between the pictures.
 */
export const CHUNK = 32 * 1024

/**
 * Loads a file in parts, so that a big book opens without downloading all of it.
 * A server that ignores ranges (for books inside archives) answers with the whole file.
 */
export class RangeLoader {
  private readonly fetchRange: FetchRange
  private readonly retryDelay: number
  private readonly closed = new AbortController()
  private length = 0

  constructor(fetchRange: FetchRange, retryDelay = 1000) {
    this.fetchRange = fetchRange
    this.retryDelay = retryDelay
  }

  /** The start of the file and its length; `first` is the whole file when it is that long. */
  async open(): Promise<{ length: number; first: Uint8Array<ArrayBuffer> }> {
    const res = await this.fetchRange(0, FIRST - 1, this.closed.signal)
    const first = new Uint8Array(await res.arrayBuffer())
    this.length = res.status === 206 ? total(res) : first.length
    return { length: this.length, first }
  }

  /** Bytes `begin` to `end` (exclusive), tried again when the connection fails. */
  async read(begin: number, end: number): Promise<Uint8Array<ArrayBuffer>> {
    for (let attempt = 1; ; attempt++) {
      try {
        const res = await this.fetchRange(begin, end - 1, this.closed.signal)
        const data = new Uint8Array(await res.arrayBuffer())
        if (res.status !== 206 || total(res) !== this.length || data.length !== end - begin) throw new FileChanged()
        return data
      } catch (e) {
        if (this.closed.signal.aborted || e instanceof FileChanged || attempt === 3) throw e
        await new Promise((resolve) => setTimeout(resolve, this.retryDelay * attempt))
      }
    }
  }

  get aborted() {
    return this.closed.signal.aborted
  }

  close() {
    this.closed.abort()
  }
}

class FileChanged extends Error {
  constructor() {
    super('The file changed while it was open.')
  }
}

function total(res: Response) {
  const length = Number(/\/(\d+)$/.exec(res.headers.get('Content-Range') ?? '')?.[1])
  if (!length) throw new Error('No length in the answer.')
  return length
}
