export type LangCode = 'all' | 'cyrillic' | 'latin' | 'digits' | 'other'
export type TextMatch = 'contains' | 'begins' | 'exact'
export type BookSort = 'title' | 'added' | 'seriesNumber' | 'shelf'
export type CoverState = 'unknown' | 'none' | 'present'
export type AccessMode = 'private' | 'public'

export interface Page<T> {
  items: T[]
  pageNumber: number
  pageSize: number
  hasNext: boolean
  total?: number
  /** Nothing has the searched words; these come close. */
  similar?: boolean
}

export interface AuthorRef { id: number; name: string }
export interface SeriesInfo { id: number; name: string; number: number }
export interface GenreRef { id: number; code: string; name: string; section: string; sectionName: string }

export interface BookSummary {
  id: number
  libraryId: number
  title: string
  fileName: string
  format: string
  fileSize: number
  lang?: string
  docDate?: string
  registeredAt: string
  annotation?: string
  cover: CoverState
  /** Grows when the cover changes; part of its URL. */
  coverVersion: number
  authors: AuthorRef[]
  series: SeriesInfo[]
  genres: GenreRef[]
  editions: number
  /** Set for books users uploaded. */
  upload?: UploadInfo
  /** The user's status and progress, when there is either. */
  reading?: { status: ReadingStatus; progress: number }
}

export type ReadingStatus = 'none' | 'wantToRead' | 'reading' | 'finished'

export type CoverRef = Pick<BookSummary, 'id' | 'title' | 'format' | 'cover' | 'coverVersion'>
export interface BookListInfo { books: number; covers: CoverRef[] }
export interface ShelfInfo extends BookListInfo { id: number; name: string; contains: boolean }
/** The user's own lists; `contains` is about the book asked for. */
export interface ShelfOverview { statuses: Record<Exclude<ReadingStatus, 'none'>, BookListInfo>; history: BookListInfo; shelves: ShelfInfo[] }

export interface UploadInfo { id: number; isPrivate: boolean; mine: boolean; uploadedBy?: string; uploadedAt: string }

export interface UploadDto {
  id: number
  fileName: string
  relPath: string
  fileSize: number
  isPrivate: boolean
  uploadedAt: string
  uploadedBy?: string
  mine: boolean
  /** Null until the scan picks the file up. */
  bookId?: number
  title?: string
  /** The file disappeared from disk; the book is hidden. */
  missing: boolean
}

export interface BookDetails {
  book: BookSummary
  convertTargets: string[]
  onShelf: boolean
  koreaderHash?: string
  /** The user may correct the book's metadata and cover. */
  canEdit: boolean
  /** Format the book is sent to an e-reader in; absent when it can't be sent. */
  sendAs?: string
}

export type MailProvider = 'smtp' | 'google'
export type MailSecurity = 'startTls' | 'tls' | 'none'
export type SecretState = 'none' | 'stored' | 'unreadable'
export interface MailSettings {
  enabled: boolean
  provider: MailProvider
  host: string
  port: number
  security: MailSecurity
  userName: string
  passwordState: SecretState
  senderAddress: string
  senderName: string
  maxAttachmentMb: number
  googleClientId: string
  googleSecretState: SecretState
  googleState: 'notConnected' | 'connected' | 'expired' | 'unreadable'
  /** Address of the connected account; the sender of its mails. */
  googleAccount: string
  publicUrl: string
  googleCallbackPath: string
  /** Everything needed is there, and mail is on. */
  configured: boolean
}

export type MailFailure =
  | 'off' | 'connect' | 'tls' | 'certificate' | 'signIn' | 'sender' | 'recipient' | 'refused' | 'tooLarge'
  | 'timeout' | 'noAddress' | 'missing' | 'unsupported' | 'conversion' | 'tooMany' | 'busy' | 'error'

/** The last sending of a book to the user's e-reader. */
export interface BookMail {
  bookId: number
  address: string
  format: string
  state: 'queued' | 'sending' | 'sent' | 'failed'
  at: string
  failure?: MailFailure
  size?: number
  limit?: number
}
export interface SendInfo {
  format: string
  /** Of the file as it would be sent; absent when it has to be converted first. */
  size?: number
  limit: number
  address?: string
  mail?: BookMail
}
export interface EReader { address?: string; sender: string }

export interface GenreValue { code: string; name: string }
/** Authors are "Last First Middle", as in the catalog. */
export interface EditValues {
  title: string
  authors: string[]
  series: { name: string; number: number }[]
  genres: GenreValue[]
  lang?: string
  docDate?: string
  annotation?: string
}
export type EditField = keyof EditValues
export interface EditForm {
  /** Sent back with a save; absent while nothing is edited. */
  version?: string
  values: EditValues
  /** What the book file says. */
  original: EditValues
  edited: (EditField | 'cover')[]
  cover: 'own' | 'none' | 'custom'
  coverVersion: number
}
export interface GenreListSection { key: string; name: string; genres: GenreValue[] }

export interface NamedCount { id: number; name: string; books: number }
export interface AlphabetGroup { prefix: string; count: number }
export interface GenreSectionInfo { key: string; name: string; books: number }
export interface GenreInfo { id: number; code: string; name: string; section: string; books: number }
export interface LibraryInfo { id: number; name: string; books: number; lastScanFinishedAt?: string; isUploads?: boolean }
export interface CatalogNode { id: number; name: string; path: string; type: 'directory' | 'zip' | 'inpx' | 'inp'; libraryId?: number }
export interface CatalogListing { current?: CatalogNode; breadcrumbs: CatalogNode[]; children: CatalogNode[]; books: Page<BookSummary> }
/** Languages (without region) and formats of the visible books, most frequent first. */
export interface FilterValues { languages: string[]; formats: string[] }
export interface Stats { books: number; authors: number; series: number; genres: number; libraries: number; lastScan?: string }

export interface SiteConfig {
  title: string
  subtitle: string
  version: string
  access: AccessMode
  alphabetMenu: boolean
  splitItems: number
  pageSize: number
  showCovers: boolean
  languages: string[]
  /** Single sign-on provider name when SSO is configured. */
  sso?: string
  /** Formats the web reader opens as server-converted EPUB. */
  readerConversions: string[]
  /** Source format → formats the server can convert it to, nearest first. */
  conversions: Record<string, string[]>
  /** Present when users may upload books. */
  uploads?: { libraryId: number; extensions: string[]; maxMegabytes: number }
  /** User name of the running Telegram bot; absent when the bot is off. */
  telegramBot?: string
  /** True when the library can send mail; absent otherwise. */
  mail?: boolean
}

export interface User {
  id: string
  userName: string
  isAdmin: boolean
  uiLanguage?: string
  hideDuplicates: boolean
  allowedLibraryIds?: number[]
  telegramLinked: boolean
  /** Telegram @name of the linked account, when it has one. */
  telegramUsername?: string
  kosyncConfigured: boolean
  hasPassword: boolean
  /** Default download format; absent means the book's own format. */
  preferredFormat?: string
}

export interface AuthResponse { accessToken: string; expiresAt: string; user: User }

export interface ShelfItem { book: BookSummary; progress: number; finished: boolean; lastOpenedAt: string }
/** Newest reading position: `location` when it came from the web reader, `koreaderPosition` when from KOReader. */
export interface Progress { bookId: number; location?: string; koreaderPosition?: string; progress: number; finished: boolean; updatedAt?: string }

export type MarkColor = 'yellow' | 'green' | 'blue' | 'pink'

/** A place (bookmark) or passage (highlight) the user marked in a book. */
export interface BookMark {
  id: number
  kind: 'bookmark' | 'highlight'
  /** EPUB CFI, or the page of a PDF. */
  location: string
  progress: number
  chapter?: string
  quote?: string
  before?: string
  after?: string
  color: MarkColor
  note?: string
  createdAt: string
  updatedAt: string
}

export type NewMark = Pick<BookMark, 'kind' | 'location' | 'progress'> & Partial<Pick<BookMark, 'chapter' | 'quote' | 'before' | 'after' | 'color' | 'note'>>

// ---- admin
export interface LibraryDto {
  id: number
  name: string
  rootPath: string
  enabled: boolean
  extensions: string[]
  scanZip: boolean
  zipCodepage: string
  inpxEnabled: boolean
  inpxSkipUnchanged: boolean
  inpxTestZip: boolean
  inpxTestFiles: boolean
  watchEnabled: boolean
  scanCron?: string
  deleteLogical: boolean
  hashContent: boolean
  lastScanStartedAt?: string
  lastScanFinishedAt?: string
  lastScanSummary?: string
  books: number
  rootExists: boolean
  /** The upload library (its folder comes from the server configuration). */
  isUploads: boolean
}

export type LibraryInput = Omit<LibraryDto, 'id' | 'lastScanStartedAt' | 'lastScanFinishedAt' | 'lastScanSummary' | 'books' | 'rootExists' | 'isUploads'>

export interface ScanStatus {
  libraryId: number
  subPath?: string
  state: 'idle' | 'queued' | 'running' | 'completed' | 'failed' | 'cancelled'
  startedAt?: string
  finishedAt?: string
  filesSeen: number
  booksAdded: number
  booksUpdated: number
  booksSkipped: number
  booksDeleted: number
  booksRestored: number
  archivesScanned: number
  archivesSkipped: number
  errors: number
  currentPath?: string
  message?: string
}

export interface ExternalConverter { source: string; target: string; command: string }

export interface AppSettings {
  title: string
  subtitle: string
  access: AccessMode
  maxItems: number
  splitItems: number
  alphabetMenu: boolean
  titleAsFilename: boolean
  showCovers: boolean
  hideDuplicates: boolean
  preferredFormats: string[]
  conversion: { builtIn: boolean; external: ExternalConverter[]; cacheSizeMb: number; timeoutSeconds: number }
  telegram: { enabled: boolean; botToken?: string; requireLinkedUser: boolean; maxItems: number }
  sso: { requireApproval: boolean }
}

export interface AdminUser {
  id: string
  userName: string
  isAdmin: boolean
  allowedLibraryIds?: number[]
  locked: boolean
  approved: boolean
  createdAt: string
  telegram: boolean
  telegramUsername?: string
  email?: string
  /** Provider name when the account is linked to single sign-on. */
  sso?: string
}

export interface DirListing { path: string; parent?: string; entries: { name: string; path: string }[] }

export type FollowKind = 'author' | 'series'

/** `target`: id of the author or series; missing while there is no book of it. */
export interface Follow { id: number; kind: FollowKind; name: string; target?: number; books: number }

/** `upTo` goes back to the server when the user has seen the books. */
export interface UnseenNews { count: number; upTo: number; books: number[] }

/** A way to be told that the server doesn't offer is missing. */
export interface Notices {
  telegram?: { on: boolean; linked: boolean; blocked: boolean; name?: string }
  mail?: { on: boolean; address?: string; newAddress?: string; suggested?: string }
}
