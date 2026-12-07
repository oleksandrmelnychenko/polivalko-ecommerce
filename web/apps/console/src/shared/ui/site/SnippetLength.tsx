import { MetricTrack } from '../MetricCard'
import './snippet-length.css'

export function SnippetLength({ length, target, auto }: { length: number; target: number; auto?: boolean }) {
  return (
    <span className="snippet-length" data-over={length > target || undefined}>
      <span>{auto ? `Авто: ${length}` : length} / {target} символів</span>
      <MetricTrack value={length} max={target} />
    </span>
  )
}
