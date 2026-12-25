import { ApiError } from '../api/client'
import type { BookMail, MailFailure, MailProvider, MailSecurity, MailSettings, SendInfo } from '../api/types'

/** The usual port of each kind of connection. */
export const MAIL_PORTS: Record<MailSecurity, number> = { startTls: 587, tls: 465, none: 25 }

/** The admin's form. Numbers stay text while they are typed. */
export interface MailForm {
  enabled: boolean
  provider: MailProvider
  host: string
  port: string
  security: MailSecurity
  userName: string
  /** Only what was typed now; the stored one never comes back from the server. */
  password: string
  removePassword: boolean
  senderAddress: string
  senderName: string
  maxAttachmentMb: string
  googleClientId: string
  googleClientSecret: string
  publicUrl: string
}

/** `origin`: the address the page is open at, suggested as the library's address while none is saved. */
export function mailForm(s: MailSettings, origin: string): MailForm {
  return {
    enabled: s.enabled,
    provider: s.provider,
    host: s.host,
    port: String(s.port),
    security: s.security,
    userName: s.userName,
    password: '',
    removePassword: false,
    senderAddress: s.senderAddress,
    senderName: s.senderName,
    maxAttachmentMb: String(s.maxAttachmentMb),
    googleClientId: s.googleClientId,
    googleClientSecret: '',
    publicUrl: s.publicUrl || origin,
  }
}

/** Changes the security, and the port with it unless the admin chose an unusual one. */
export function withSecurity(form: MailForm, security: MailSecurity): MailForm {
  const usual = form.port.trim() === String(MAIL_PORTS[form.security])
  return { ...form, security, port: usual ? String(MAIL_PORTS[security]) : form.port }
}

/** The server gives a stored password only to the mail server it was entered for. */
export function needsPasswordAgain(form: MailForm, saved: MailSettings): boolean {
  return (
    saved.passwordState === 'stored' && !form.password && !form.removePassword
    && (form.host.trim().toLowerCase() !== saved.host.toLowerCase() || Number(form.port) !== saved.port || form.security !== saved.security)
  )
}

/**
 * What the server is sent. A secret that wasn't typed is left out, which keeps the stored one. The fields of the way that isn't
 * chosen are not on the page, so they stay as saved.
 */
export function mailInput(form: MailForm, saved: MailSettings) {
  const old = mailForm(saved, '')
  const { password, googleClientSecret, port, maxAttachmentMb, ...rest } =
    form.provider === 'google'
      ? { ...old, enabled: form.enabled, provider: form.provider, senderName: form.senderName, maxAttachmentMb: form.maxAttachmentMb, googleClientId: form.googleClientId, googleClientSecret: form.googleClientSecret, publicUrl: form.publicUrl }
      : { ...form, googleClientId: old.googleClientId, googleClientSecret: '', publicUrl: old.publicUrl }
  return {
    ...rest,
    port: Number(port) || 0,
    maxAttachmentMb: Number(maxAttachmentMb) || 0,
    ...(password && { password }),
    ...(googleClientSecret && { googleClientSecret }),
  }
}

/** The address Google has to send the admin back to; undefined while the library's address is no usable one. */
export function redirectAddress(publicUrl: string, path: string): string | undefined {
  try {
    const url = new URL(publicUrl.trim())
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.origin + path : undefined
  } catch {
    return undefined
  }
}

/** The `code` of a refusal the API explains with one. */
export function errorCode(error: unknown): string | undefined {
  const body = error instanceof ApiError ? error.body : undefined
  const code = body && typeof body === 'object' ? (body as { code?: unknown }).code : undefined
  return typeof code === 'string' ? code : undefined
}

export interface SendRefusal {
  /** `lost`: the server no longer knows about the mail, e.g. after a restart. */
  failure: MailFailure | 'lost'
  size?: number
  limit?: number
}

export type SendState =
  | { kind: 'ready' }
  | { kind: 'busy'; mail: BookMail }
  | { kind: 'sent'; mail: BookMail }
  | ({ kind: 'failed' } & SendRefusal)
  | { kind: 'tooLarge'; size: number; limit: number }

/**
 * What the send button shows.
 * @param asked the user asked for a mail since the page was opened
 * @param refusal why the last click was turned down
 */
export function sendState(info: SendInfo | undefined, asked: boolean, refusal?: SendRefusal): SendState {
  if (info?.size !== undefined && info.size > info.limit) return { kind: 'tooLarge', size: info.size, limit: info.limit }
  if (refusal) return { kind: 'failed', ...refusal }
  const mail = info?.mail
  if (!mail) return asked && info ? { kind: 'failed', failure: 'lost' } : { kind: 'ready' }
  if (mail.state === 'sent') return { kind: 'sent', mail }
  if (mail.state === 'failed') return { kind: 'failed', failure: mail.failure ?? 'error', size: mail.size, limit: mail.limit }
  return { kind: 'busy', mail }
}

/** The time for today, otherwise date and time. */
export function sentAt(iso: string, lang: string, now = new Date()): string {
  const d = new Date(iso)
  return d.toDateString() === now.toDateString()
    ? d.toLocaleTimeString(lang, { hour: '2-digit', minute: '2-digit' })
    : d.toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' })
}
