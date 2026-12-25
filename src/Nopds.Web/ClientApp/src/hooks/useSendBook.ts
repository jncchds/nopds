import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query'
import { api, ApiError } from '../api/client'
import type { BookMail, MailFailure, SendInfo } from '../api/types'
import { errorCode, sendState, type SendRefusal } from '../lib/mail'

const isOff = (error: unknown) => error instanceof ApiError && error.status === 404

/** Without mail the button goes away, here and on other pages. */
const hide = (qc: QueryClient) => Promise.all(['config', 'book'].map((k) => qc.invalidateQueries({ queryKey: [k] })))

/** Sends a book to the user's e-reader and follows the mail until it is out. */
export function useSendBook(bookId: number, enabled: boolean) {
  const qc = useQueryClient()
  const key = ['send', bookId]
  const [asked, setAsked] = useState(false)
  const [refusal, setRefusal] = useState<SendRefusal>()
  const info = useQuery({
    queryKey: key,
    queryFn: () => api<SendInfo>(`/books/${bookId}/send`),
    enabled,
    staleTime: 0,
    refetchInterval: (q) => (!isOff(q.state.error) && ['queued', 'sending'].includes(q.state.data?.mail?.state ?? '') ? 1500 : false),
  })

  const send = useMutation({
    mutationFn: async () => {
      // An answer still on its way would show the state from before the click.
      await qc.cancelQueries({ queryKey: key })
      return api<BookMail>(`/books/${bookId}/send`, { method: 'POST' })
    },
    onSuccess: (mail) => {
      setAsked(true)
      qc.setQueryData<SendInfo>(key, (old) => old && { ...old, mail })
      void qc.invalidateQueries({ queryKey: key })
    },
    onError: (error) => {
      const body = error instanceof ApiError ? (error.body as { size?: number; limit?: number } | undefined) : undefined
      setRefusal({ failure: (errorCode(error) as MailFailure | undefined) ?? 'error', size: body?.size, limit: body?.limit })
      if (isOff(error)) void hide(qc)
    },
  })

  // Mail can go away while a book waits, e.g. when Google ends the connection.
  const off = isOff(info.error)
  useEffect(() => {
    if (off) void hide(qc)
  }, [off, qc])

  const state = sendState(info.data, asked, refusal ?? (asked && off ? { failure: 'off' } : undefined))
  const sent = asked && state.kind === 'sent'
  useEffect(() => {
    // A sent book counts as opened, like a downloaded one.
    if (sent) for (const k of ['book', 'shelf', 'shelves']) void qc.invalidateQueries({ queryKey: [k] })
  }, [sent, qc])

  const click = () => {
    setRefusal(undefined)
    if (info.data && !info.data.address) setRefusal({ failure: 'noAddress' })
    else send.mutate()
  }

  return { state, busy: send.isPending || state.kind === 'busy', click }
}
