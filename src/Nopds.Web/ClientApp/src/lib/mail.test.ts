import { describe, expect, it } from 'vitest'
import { ApiError } from '../api/client'
import type { BookMail, MailSettings } from '../api/types'
import { errorCode, mailForm, mailInput, needsPasswordAgain, redirectAddress, sendState, sentAt, withSecurity } from './mail'

const saved: MailSettings = {
  enabled: true, provider: 'smtp', host: 'smtp.example.org', port: 587, security: 'startTls', userName: 'library', passwordState: 'stored',
  senderAddress: 'library@example.org', senderName: 'Library', maxAttachmentMb: 25, googleClientId: '', googleSecretState: 'none',
  googleState: 'notConnected', googleAccount: '', publicUrl: '', googleCallbackPath: '/callback', configured: true,
}
const form = mailForm(saved, 'https://books.example.org')
const mail: BookMail = { bookId: 1, address: 'a@example.org', format: 'epub', state: 'sent', at: '2026-12-25T10:00:00Z' }

describe('mail settings form', () => {
  it('leaves secrets out unless they were typed', () => {
    expect(mailInput(form, saved)).not.toHaveProperty('password')
    expect(mailInput(form, saved)).not.toHaveProperty('googleClientSecret')
    expect(mailInput({ ...form, password: 'p' }, saved)).toMatchObject({ password: 'p', port: 587, maxAttachmentMb: 25 })
    expect(mailInput({ ...form, provider: 'google', googleClientSecret: 's' }, saved)).toMatchObject({ googleClientSecret: 's' })
    expect(mailInput({ ...form, port: 'x' }, saved).port).toBe(0)
  })

  it('keeps the fields of the way that is not chosen as saved', () => {
    // The suggested address may be one Google does not take; that must not stop an SMTP server from being saved.
    expect(mailInput(mailForm(saved, 'http://10.0.0.5'), saved).publicUrl).toBe('')
    const google = mailInput({ ...form, provider: 'google', host: 'half typed', password: 'p', removePassword: true, googleClientId: 'id', senderName: 'New' }, saved)
    expect(google).toMatchObject({ provider: 'google', host: 'smtp.example.org', removePassword: false, googleClientId: 'id', senderName: 'New', publicUrl: 'https://books.example.org' })
    expect(google).not.toHaveProperty('password')
  })

  it('suggests the address the page is open at until one is saved', () => {
    expect(form.publicUrl).toBe('https://books.example.org')
    expect(mailForm({ ...saved, publicUrl: 'https://other.example.org' }, 'http://10.0.0.5').publicUrl).toBe('https://other.example.org')
  })

  it('moves the port with the security only when it was the usual one', () => {
    expect(withSecurity(form, 'tls').port).toBe('465')
    expect(withSecurity({ ...form, port: '2525' }, 'tls').port).toBe('2525')
  })

  it('asks for the password again when it would go to another server', () => {
    expect(needsPasswordAgain(form, saved)).toBe(false)
    expect(needsPasswordAgain({ ...form, host: 'SMTP.example.org ' }, saved)).toBe(false)
    expect(needsPasswordAgain({ ...form, host: 'evil.example.org' }, saved)).toBe(true)
    expect(needsPasswordAgain({ ...form, port: '25' }, saved)).toBe(true)
    expect(needsPasswordAgain({ ...form, security: 'none' }, saved)).toBe(true)
    expect(needsPasswordAgain({ ...form, port: '25', password: 'new' }, saved)).toBe(false)
    expect(needsPasswordAgain({ ...form, port: '25' }, { ...saved, passwordState: 'none' })).toBe(false)
  })

  it('builds the redirect address from the address of the library', () => {
    expect(redirectAddress(' https://books.example.org/ ', '/callback')).toBe('https://books.example.org/callback')
    expect(redirectAddress('books.example.org', '/callback')).toBeUndefined()
    expect(redirectAddress('', '/callback')).toBeUndefined()
  })

  it('reads the code of a refusal', () => {
    expect(errorCode(new ApiError(400, 'x', { error: 'x', code: 'host' }))).toBe('host')
    expect(errorCode(new ApiError(502, 'x', 'Bad gateway'))).toBeUndefined()
    expect(errorCode(new Error('x'))).toBeUndefined()
  })
})

describe('send button', () => {
  const info = { format: 'epub', size: 100, limit: 1000, address: 'a@example.org' }

  it('follows the mail', () => {
    expect(sendState(undefined, false).kind).toBe('ready')
    expect(sendState(info, false).kind).toBe('ready')
    expect(sendState({ ...info, mail: { ...mail, state: 'queued' } }, true).kind).toBe('busy')
    expect(sendState({ ...info, mail: { ...mail, state: 'sending' } }, true).kind).toBe('busy')
    expect(sendState({ ...info, mail }, true).kind).toBe('sent')
    expect(sendState({ ...info, mail: { ...mail, state: 'failed', failure: 'timeout' } }, true)).toMatchObject({ kind: 'failed', failure: 'timeout' })
  })

  it('says when the server forgot a mail it was asked for', () => {
    expect(sendState(info, true)).toEqual({ kind: 'failed', failure: 'lost' })
  })

  it('shows a refused click before the mail sent earlier', () => {
    expect(sendState({ ...info, mail }, true, { failure: 'tooMany' })).toMatchObject({ kind: 'failed', failure: 'tooMany' })
  })

  it('does not offer what is known to be too large', () => {
    expect(sendState({ ...info, size: 2000, mail }, true)).toEqual({ kind: 'tooLarge', size: 2000, limit: 1000 })
    expect(sendState({ ...info, size: undefined }, false).kind).toBe('ready')
  })

  it('shows only the time for today', () => {
    const at = new Date(2026, 11, 25, 14, 32)
    expect(sentAt(at.toISOString(), 'de', new Date(2026, 11, 25, 20))).toBe('14:32')
    expect(sentAt(at.toISOString(), 'de', new Date(2026, 11, 26, 1))).toContain('2026')
  })
})
