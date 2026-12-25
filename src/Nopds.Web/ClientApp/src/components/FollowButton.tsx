import { useTranslation } from 'react-i18next'
import clsx from 'clsx'
import { Bell, Check, X } from 'lucide-react'
import type { FollowKind } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { useFollowChange, useFollows } from '../hooks/useFollows'
import { followOf } from '../lib/follows'
import { errorCode } from '../lib/mail'

/** Follows an author or series, or stops. Nothing for anonymous visitors. */
export function FollowButton({ kind, target }: { kind: FollowKind; target: number }) {
  const { t } = useTranslation()
  const { user } = useAuth()
  const follows = useFollows()
  const change = useFollowChange()
  if (!user || !follows.data) return null
  const follow = followOf(follows.data, kind, target)
  return (
    <>
      <button
        type="button"
        className={clsx('btn-secondary group', follow && 'border-accent bg-accent-faint text-accent hover:text-accent')}
        aria-pressed={!!follow}
        aria-label={t('follows.follow')}
        disabled={change.isPending}
        onClick={() => change.mutate(follow ? { id: follow.id } : { kind, target })}
      >
        {follow ? (
          <>
            {/* Both texts share one place, so the button keeps its width. */}
            <Check className="h-4 w-4 group-hover:hidden group-focus-visible:hidden" />
            <X className="hidden h-4 w-4 group-hover:block group-focus-visible:block" />
            <span className="grid">
              <span className="col-start-1 row-start-1 group-hover:invisible group-focus-visible:invisible">{t('follows.following')}</span>
              <span className="invisible col-start-1 row-start-1 group-hover:visible group-focus-visible:visible">{t('follows.unfollow')}</span>
            </span>
          </>
        ) : (
          <><Bell className="h-4 w-4" /> {t('follows.follow')}</>
        )}
      </button>
      {change.error && (
        <span role="alert" className="text-sm text-danger">
          {errorCode(change.error) === 'tooManyFollows' ? t('follows.tooMany') : change.error.message}
        </span>
      )}
    </>
  )
}
