import { useParams } from 'react-router'
import { useSeriesName } from '../api/hooks'
import { FollowButton } from '../components/FollowButton'
import { InfiniteBooks } from '../components/InfiniteBooks'
import { PageTitle } from '../components/ui'

export default function SeriesPage() {
  const { id } = useParams()
  const seriesId = Number(id)
  const series = useSeriesName(seriesId)
  return (
    <>
      <PageTitle actions={series.data && <FollowButton kind="series" target={seriesId} />}>{series.data?.name ?? '…'}</PageTitle>
      <InfiniteBooks filter={{ series: seriesId, sort: 'seriesNumber', dupes: true }} />
    </>
  )
}
