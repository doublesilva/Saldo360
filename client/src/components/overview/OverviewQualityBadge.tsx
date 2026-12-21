import { useEffect, useRef, type ReactNode } from 'react'
import { Tag } from '../ui/Tag'
import type { BankSource, DashboardOverview } from '../../api/overview'
import type { PlanActualDashboard } from '../../api/planActual'
import { OverviewSyncHealth, OverviewSyncLine } from './OverviewSync'
import { syncHealthSummaryLabel } from '../../api/syncHealth'
import { qualityPoints, syncedLabel } from './qualityPoints'
import { Skeleton } from './OverviewSkeleton'

/**
 * Selo único de qualidade dos dados (F10/V3), no cabeçalho: quando o banco foi sincronizado e quantos pontos estão parciais. Abre os motivos, a saúde da
 * sincronização e o botão de sincronizar. O dado parcial continua visível (contagem sempre presente) sem repetir "cobertura parcial" no corpo da tela.
 */

export function OverviewQualityBadge({ quality, plan, loading, short, source, open, onOpenChange, workspaceId, onSynced, onOpenAutomation, origin }: {
  quality: DashboardOverview['quality'] | undefined; plan: PlanActualDashboard | null; open: boolean; onOpenChange: (open: boolean) => void
  /** Enquanto carrega, guarda a linha do selo: ele só chega com os dados e empurrava a tela inteira. */
  loading: boolean
  /** Texto curto, para caber em uma linha no celular. */
  short: boolean
  /** Origem bancária das contas do recorte exibido (da mesma resposta dos indicadores). */
  source?: BankSource | null
  workspaceId: string; onSynced: () => void; onOpenAutomation: (connectionIds: string[]) => void
  /** Origem e horário dos valores do resumo: centralizados aqui, em vez de repetidos no corpo da tela. */
  origin?: ReactNode
}) {
  const panel = useRef<HTMLElement>(null)
  useEffect(() => {
    if (!open) return
    panel.current?.focus()
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') onOpenChange(false) }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [open, onOpenChange])
  if (!quality && !plan) return loading ? <div className="ov-quality-badge"><Skeleton width="14rem" height="1.9rem" /></div> : null
  const points = qualityPoints(quality, plan)
  const sync = plan?.sync ?? null
  const health = sync?.health
  // Sincronização fora do normal vem primeiro no selo: é a causa mais comum de dado desatualizado.
  const synced = health && health.state !== 'UpToDate' ? `${short ? 'Sincronização' : 'Sincronização bancária'}: ${syncHealthSummaryLabel(health)}`
    : syncedLabel(source, sync?.latestSuccessAt, sync !== null, short)
  const attention = points.length > 0 || Boolean(health && health.state !== 'UpToDate')
  // Sem a avaliação do servidor não se afirma que os dados estão completos.
  const label = !quality ? synced : `${synced} · ${points.length === 0 ? 'dados completos' : `${points.length} ${points.length === 1 ? 'ponto parcial' : 'pontos parciais'}`}`
  return <div className="ov-quality-badge">
    <button type="button" className={`ov-quality-badge__button${attention ? ' ov-quality-badge__button--partial' : ''}`} aria-haspopup="dialog" aria-expanded={open}
      aria-controls="ov-quality-panel" onClick={() => onOpenChange(!open)}>{label}</button>
    {open && <section id="ov-quality-panel" ref={panel} tabIndex={-1} className="ov-bell__panel ov-quality-badge__panel" role="dialog" aria-labelledby="ov-quality-title">
      <header className="ov-bell__head">
        <h3 id="ov-quality-title">Qualidade dos dados</h3>
        <button type="button" className="ov-link" onClick={() => onOpenChange(false)}>Fechar</button>
      </header>
      {sync && <OverviewSyncHealth sync={sync} onOpenAutomation={ids => { onOpenChange(false); onOpenAutomation(ids) }} />}
      {sync && <OverviewSyncLine workspaceId={workspaceId} sync={sync} onSynced={onSynced} />}
      {origin}
      {!quality ? null : points.length === 0 ? <p className="ov-meta">Nenhum ponto parcial nos dados deste mês.</p>
        : <ul className="ov-quality-badge__list">{points.map(point => <li key={point.key}>
          <strong>{point.label}</strong> <Tag tone="warning">{point.state === 'Partial' ? 'Parcial' : 'Indisponível'}</Tag>
          <p className="ov-meta">{point.reasons.length > 0 ? point.reasons.join(' ') : 'A cobertura disponível limita a conferência deste bloco.'}</p>
        </li>)}</ul>}
    </section>}
  </div>
}
