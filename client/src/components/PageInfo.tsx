import type { ReactNode } from 'react'
import './PageInfo.css'

export function PageInfo({ title, children }: { title: string; children: ReactNode }) {
  return <details className="page-info" onKeyDown={event => {
    if (event.key !== 'Escape' || !event.currentTarget.open) return
    event.stopPropagation()
    event.currentTarget.open = false
    event.currentTarget.querySelector('summary')?.focus()
  }}>
    <summary aria-label={`Informações sobre ${title}`} title={`Informações sobre ${title}`}>
      <span aria-hidden="true">i</span>
    </summary>
    <div className="page-info__panel">{children}</div>
  </details>
}
