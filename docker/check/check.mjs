// Checks a running container from the outside; .github/workflows/image.yml runs the steps in this order:
//   books <dir>   writes a few generated books
//   seed          fills version 0.1.5 with users, reading positions, uploads and settings
//   upgraded      after the first start of the new version: all of that is right
//   features      what needs the image's native libraries and files: PDF, covers, conversion, the web app, headers
//   restored      after restoring a backup into empty volumes: everything is back
//   lostkeys      the same without the folder "keys": the mail password has to be entered again, sign-ins survive
// Needs only Node. NOPDS_URL (default http://localhost:8080) and CHECK_STATE (a file kept between the steps).
import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { crc32, deflateSync } from 'node:zlib'

const base = process.env.NOPDS_URL ?? 'http://localhost:8080'
const stateFile = process.env.CHECK_STATE ?? 'check-state.json'
const admin = { userName: 'admin', password: process.env.NOPDS_ADMIN_PASSWORD ?? 'changeme' }
const reader = { userName: 'olena', password: 'read-books-123' }
const syncPassword = 'sync-pass'

// ---- books

const fb2 = (title, first, last, paragraphs, id) => `<?xml version="1.0" encoding="utf-8"?>
<FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0"><description><title-info><genre>prose_classic</genre>
<author><first-name>${first}</first-name><last-name>${last}</last-name></author><book-title>${title}</book-title><lang>uk</lang>
</title-info><document-info><id>${id}</id></document-info></description><body><section><title><p>Розділ 1</p></title>
${Array.from({ length: paragraphs }, (_, i) => `<p>Абзац ${i + 1}. Книжка для перевірки образу.</p>`).join('\n')}
</section></body></FictionBook>`

/** One red page, with the title and author in the document information. */
function pdf(title, author) {
  const utf16 = (s) => 'FEFF' + Buffer.from(s, 'utf16le').swap16().toString('hex')
  const page = '1 0 0 rg 0 0 300 400 re f'
  const objects = [
    '<</Type/Catalog/Pages 2 0 R>>',
    '<</Type/Pages/Count 1/Kids[3 0 R]>>',
    '<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 400]/Resources<<>>/Contents 4 0 R>>',
    `<</Length ${page.length}>>\nstream\n${page}\nendstream`,
    `<</Title<${utf16(title)}>/Author<${utf16(author)}>>>`,
  ]
  let file = '%PDF-1.4\n'
  const offsets = objects.map((body, i) => {
    const at = file.length
    file += `${i + 1} 0 obj\n${body}\nendobj\n`
    return at
  })
  const table = offsets.map((o) => `${String(o).padStart(10, '0')} 00000 n \n`).join('')
  return file + `xref\n0 6\n0000000000 65535 f \n${table}trailer\n<</Size 6/Root 1 0 R/Info 5 0 R>>\nstartxref\n${file.length}\n%%EOF`
}

function png(width, height, [r, g, b]) {
  const chunk = (type, data) => {
    const body = Buffer.concat([Buffer.from(type), data])
    const out = Buffer.alloc(body.length + 8)
    out.writeUInt32BE(data.length, 0)
    body.copy(out, 4)
    out.writeUInt32BE(crc32(body), body.length + 4)
    return out
  }
  const header = Buffer.alloc(13)
  header.writeUInt32BE(width, 0)
  header.writeUInt32BE(height, 4)
  header.set([8, 2, 0, 0, 0], 8)
  const row = Buffer.concat([Buffer.from([0]), Buffer.concat(Array.from({ length: width }, () => Buffer.from([r, g, b])))])
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', header),
    chunk('IDAT', deflateSync(Buffer.concat(Array.from({ length: height }, () => row)))),
    chunk('IEND', Buffer.alloc(0)),
  ])
}

function books(dir) {
  mkdirSync(dir, { recursive: true })
  writeFileSync(join(dir, 'web.fb2'), fb2('Прочитана на сайті', 'Марія', 'Вебова', 200, 'check-1'))
  writeFileSync(join(dir, 'device.fb2'), fb2('Прочитана на пристрої', 'Іван', 'Кобзар', 200, 'check-2'))
  writeFileSync(join(dir, 'done.fb2'), fb2('Дочитана', 'Іван', 'Кобзар', 50, 'check-3'))
  writeFileSync(join(dir, 'opened.fb2'), fb2('Лише відкрита', 'Іван', 'Кобзар', 50, 'check-4'))
  writeFileSync(join(dir, 'scan-0001.pdf'), pdf('Атлас річок', 'Олена Картограф'), 'latin1')
}

// ---- talking to the app

async function call(method, path, { token, body, headers = {}, ok = true } = {}) {
  const form = body instanceof FormData
  const res = await fetch(base + path, {
    method,
    redirect: 'manual',
    headers: { ...(token && { Authorization: `Bearer ${token}` }), ...(body && !form && { 'Content-Type': 'application/json' }), ...headers },
    body: form || body === undefined ? body : JSON.stringify(body),
  })
  if (ok) assert.ok(res.ok, `${method} ${path}: ${res.status} ${res.ok ? '' : await res.text()}`)
  return res
}

const get = async (path, token) => (await call('GET', path, { token })).json()

async function signIn(user) {
  const res = await call('POST', '/api/v1/auth/login', { body: user })
  return { token: (await res.json()).accessToken, session: cookieOf(res) }
}

const cookieOf = (res) => /nopds_rt=([^;]+)/.exec(res.headers.get('set-cookie') ?? '')?.[1]

/** Continues a session from an earlier step, as a browser does that was signed in before the update. */
async function resume(state) {
  const res = await call('POST', '/api/v1/auth/refresh', { headers: { Cookie: `nopds_rt=${state.session}` } })
  state.session = cookieOf(res)
  return (await res.json()).accessToken
}

async function scan(token, library) {
  const started = Date.now()
  await call('POST', `/api/v1/admin/libraries/${library}/scan`, { token })
  while (Date.now() - started < 120_000) {
    await new Promise((r) => setTimeout(r, 500))
    const s = (await get('/api/v1/admin/scan', token)).find((x) => x.libraryId === library)
    if (s && ['completed', 'failed', 'cancelled'].includes(s.state) && Date.parse(s.finishedAt) >= started) {
      assert.equal(s.state, 'completed')
      return
    }
  }
  assert.fail('the scan did not finish')
}

const bookList = async (token, query = '') => (await get(`/api/v1/books?pageSize=100${query}`, token)).items

const kosync = (method, path, body) =>
  call(method, '/kosync' + path, { body, headers: { 'x-auth-user': reader.userName, 'x-auth-key': createHash('md5').update(syncPassword).digest('hex') } })

function near(actual, expected, what) {
  assert.ok(Math.abs(actual - expected) < 0.001, `${what}: ${actual}, not ${expected}`)
}

// ---- steps

async function seed(state) {
  const { token } = await signIn(admin)
  const config = await get('/api/v1/config')
  assert.equal(config.version, '0.1.5')
  const library = await (await call('POST', '/api/v1/admin/libraries', { token, body: { name: 'Books', rootPath: '/books' } })).json()
  await scan(token, library.id)
  state.library = library.id
  state.books = Object.fromEntries((await bookList(token)).map((b) => [b.fileName, b.id]))
  assert.equal(Object.keys(state.books).length, 5)

  await call('POST', '/api/v1/admin/users', { token, body: { ...reader, isAdmin: false, allLibraries: true } })
  const settings = await get('/api/v1/admin/settings', token)
  await call('PUT', '/api/v1/admin/settings', { token, body: { ...settings, title: 'Домашня бібліотека', maxItems: 33 } })

  const user = await signIn(reader)
  state.session = user.session
  await call('PUT', '/api/v1/me/kosync', { token: user.token, body: { password: syncPassword } })
  state.feed = (await (await call('POST', '/api/v1/me/feed-token', { token: user.token })).json()).token
  assert.ok(state.feed)

  await call('PUT', `/api/v1/progress/${state.books['web.fb2']}`, { token: user.token, body: { location: 'epubcfi(/6/2!/4/40)', progress: 0.42, finished: false } })
  await call('PUT', `/api/v1/progress/${state.books['done.fb2']}`, { token: user.token, body: { location: 'epubcfi(/6/2!/4/98)', progress: 1, finished: true } })
  await call('GET', `/api/v1/books/${state.books['opened.fb2']}/content`, { token: user.token })
  const device = await get(`/api/v1/books/${state.books['device.fb2']}`, user.token)
  state.document = device.koreaderHash
  await call('GET', `/api/v1/books/${state.books['device.fb2']}/download`, { token: user.token })
  await kosync('PUT', '/syncs/progress', { document: state.document, progress: '/body/DocFragment[1]/body/p[60]/text().0', percentage: 0.3, device: 'KOReader', device_id: 'A1' })

  for (const isPrivate of [true, false]) {
    const form = new FormData()
    const name = isPrivate ? 'private.fb2' : 'public.fb2'
    form.append('files', new Blob([fb2(isPrivate ? 'Моя таємна' : 'Для всіх', 'Олена', 'Читачка', 20, name)]), name)
    form.append('isPrivate', String(isPrivate))
    await call('POST', '/api/v1/uploads', { token: user.token, body: form })
  }
  await until(async () => (await get('/api/v1/uploads', user.token)).every((u) => u.bookId), 'uploads in the catalog')
}

async function until(done, what) {
  for (let i = 0; i < 60; i++) {
    if (await done()) return
    await new Promise((r) => setTimeout(r, 1000))
  }
  assert.fail(`gave up waiting: ${what}`)
}

/** Everything the seed made; also true after a backup was restored. */
async function data(state) {
  const token = await resume(state)
  const config = await get('/api/v1/config')
  assert.equal(config.version, readFileSync(new URL('../../VERSION', import.meta.url), 'utf8').trim())
  assert.equal(config.title, 'Домашня бібліотека')
  assert.equal(config.pageSize, 33)

  const position = (name) => get(`/api/v1/progress/${state.books[name]}`, token)
  const web = await position('web.fb2')
  near(web.progress, 0.42, 'web position')
  assert.equal(web.location, 'epubcfi(/6/2!/4/40)')
  near((await position('device.fb2')).progress, 0.3, 'position from KOReader')
  const synced = await (await kosync('GET', `/syncs/progress/${state.document}`)).json()
  assert.equal(synced.progress, '/body/DocFragment[1]/body/p[60]/text().0')

  const titles = async (status) => (await bookList(token, `&status=${status}`)).map((b) => b.title).sort()
  assert.deepEqual(await titles('reading'), ['Прочитана на пристрої', 'Прочитана на сайті'])
  assert.deepEqual(await titles('finished'), ['Дочитана'])
  assert.equal((await get('/api/v1/shelf', token)).items.length, 4)

  const uploads = await get('/api/v1/uploads', token)
  assert.deepEqual(uploads.map((u) => [u.fileName, u.isPrivate, u.missing]).sort(), [['private.fb2', true, false], ['public.fb2', false, false]])
  const feed = await (await call('GET', `/opds/t/${state.feed}/search/books/m/${encodeURIComponent('кобзар дочитана')}/`)).text()
  assert.match(feed, /Дочитана/)
  return token
}

async function upgraded(state) {
  await data(state)
  assert.equal((await call('GET', '/api/v1/books', { ok: false })).status, 401)
}

async function features(state) {
  const { token } = await signIn(admin)
  await scan(token, state.library)
  const id = state.books['scan-0001.pdf']
  const read = (await get(`/api/v1/books/${id}`, token)).book
  assert.equal(read.title, 'Атлас річок', 'title of the PDF')
  assert.deepEqual(read.authors.map((a) => a.name ?? a.fullName), ['Картограф Олена'])

  // PDFium draws the page, SkiaSharp makes the picture.
  const cover = await call('GET', `/api/v1/books/${id}/cover`, { token })
  assert.match(cover.headers.get('content-type'), /^image\/(jpeg|png)/)
  const thumb = Buffer.from(await (await call('GET', `/api/v1/books/${id}/thumb`, { token })).arrayBuffer())
  assert.equal(thumb.toString('latin1', 0, 4) + thumb.toString('latin1', 8, 12), 'RIFFWEBP')

  const epub = Buffer.from(await (await call('GET', `/api/v1/books/${state.books['web.fb2']}/download?format=epub`, { token })).arrayBuffer())
  assert.equal(epub.toString('latin1', 0, 2), 'PK')
  assert.ok(epub.includes('application/epub+zip'))

  // A correction with a cover of its own.
  const form = new FormData()
  form.append('edit', JSON.stringify({ edited: ['title'], values: { title: 'Виправлена назва' }, cover: 'upload' }))
  form.append('cover', new Blob([png(300, 450, [20, 90, 60])], { type: 'image/png' }), 'cover.png')
  await call('PUT', `/api/v1/books/${state.books['opened.fb2']}/edit`, { token, body: form })

  const mail = { enabled: true, provider: 'smtp', host: 'mail.example.org', port: 587, security: 'startTls', userName: 'library', password: 'secret-1', senderAddress: 'books@example.org', maxAttachmentMb: 25 }
  await call('PUT', '/api/v1/admin/mail', { token, body: mail })

  const user = await resume(state)
  await call('POST', '/api/v1/shelves', { token: user, body: { name: 'На літо', book: id } })
  await call('POST', `/api/v1/books/${state.books['web.fb2']}/marks`, { token: user, body: { kind: 'bookmark', location: 'epubcfi(/6/2!/4/10)', progress: 0.1 } })
  await extras(state, token, user)
  assert.equal((await get('/api/v1/admin/mail', token)).passwordState, 'stored')

  // The web app: pages carry the policy that keeps scripts in books from running, files come compressed.
  for (const path of ['/', `/book/${id}`, `/read/${id}`, '/index.html']) {
    const res = await call('GET', path)
    const policy = res.headers.get('content-security-policy') ?? ''
    assert.match(policy, /script-src 'self' 'wasm-unsafe-eval';/, path)
    assert.equal(res.headers.get('x-content-type-options'), 'nosniff')
  }
  const page = await (await call('GET', '/')).text()
  const files = [...page.matchAll(/(?:src|href)="(\/assets\/[^"]+)"/g)].map((m) => m[1])
  assert.ok(files.some((f) => f.endsWith('.js')) && files.some((f) => f.endsWith('.css')), 'scripts and styles in the page')
  for (const file of [...files, '/sw.js', '/manifest.webmanifest']) {
    const res = await call('GET', file, { headers: { 'Accept-Encoding': 'br, gzip' } })
    if (file.endsWith('.js')) assert.match(res.headers.get('content-encoding') ?? '', /br|gzip/, file)
  }
}

/** What the new version added in the step before. */
async function extras(state, token, user) {
  const edited = (await get(`/api/v1/books/${state.books['opened.fb2']}`, token)).book
  assert.equal(edited.title, 'Виправлена назва')
  const cover = await call('GET', `/api/v1/books/${edited.id}/cover?v=${edited.coverVersion}`, { token })
  assert.equal(cover.headers.get('content-type'), 'image/jpeg')
  const shelves = (await get('/api/v1/shelves', user)).shelves
  assert.deepEqual(shelves.map((s) => s.name), ['На літо'])
  assert.deepEqual((await bookList(user, `&onShelf=${shelves[0].id}`)).map((b) => b.title), ['Атлас річок'])
  assert.equal((await get(`/api/v1/books/${state.books['web.fb2']}/marks`, user)).length, 1)
}

async function restored(state, password = 'stored') {
  const user = await data(state)
  const { token } = await signIn(admin)
  await extras(state, token, user)
  assert.equal((await get('/api/v1/admin/mail', token)).passwordState, password)
  assert.equal((await get('/api/v1/config')).mail ?? false, password === 'stored')
}

const steps = { seed, upgraded, features, restored, lostkeys: (state) => restored(state, 'unreadable') }
const [step, argument] = process.argv.slice(2)
if (step === 'books') {
  books(argument)
} else {
  const state = step === 'seed' ? {} : JSON.parse(readFileSync(stateFile, 'utf8'))
  await steps[step](state)
  writeFileSync(stateFile, JSON.stringify(state))
}
console.log(`${step}: ok`)
