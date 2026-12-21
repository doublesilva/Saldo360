import { Tag } from '../ui/Tag'
import { BudgetBar } from '../ui/BudgetBar'
import type { BudgetControl } from '../../api/overview'
import { Icon } from '../Icon'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { isZeroAmount, money, percentText } from './overviewText'

/**
 * Orçamento PF do mês em uma olhada: total projetado, meta e a barra com o realizado, o que ainda está previsto e o que passa da meta (marcada na barra). Vale para todas as contas PF,
 * qualquer que seja a conta do topo; a composição e a origem dos dados ficam em "Orçamento mensal".
 */
export function OverviewBudgetSummary({ control, loading, onOpen }: { control: BudgetControl | null; loading: boolean; onOpen: () => void }) {
  const total = control?.total ?? null
  const target = total !== null && total.targetDefined ? total.target : null
  const exceeded = target !== null && total?.status === 'Exceeded'
  return <section className="ov-card ov-budget-summary" aria-labelledby="ov-budget-summary-title" aria-busy={loading || undefined}>
    <header className="ov-card__head">
      <h3 id="ov-budget-summary-title" className="ov-card__title"><Icon name="target" />Orçamento PF</h3>
      {!loading && total && target !== null && !isZeroAmount(target) && <Tag tone={exceeded ? 'warning' : 'neutral'}>{percentText(total.projectedPercent) ?? '—'} da meta</Tag>}
    </header>
    {loading ? <><LoadingNote>Carregando o orçamento</LoadingNote><Skeleton width="min(12rem, 80%)" height="2rem" /><Skeleton width="100%" height=".9rem" /></>
      : total === null ? <p className="ov-empty">O orçamento não está disponível agora.</p> : <>
        <div>
          <p className="ov-budget-summary__value">{money(total.projected)}</p>
          <p className="ov-meta">Consumo projetado · {target === null ? 'Meta não configurada' : isZeroAmount(target) ? 'Meta definida em R$ 0,00' : `Meta de ${money(target)}`}</p>
        </div>
        {target !== null && <BudgetBar label="Total previsto do orçamento PF" realized={total.realized} projected={total.projected} target={target} percent={total.projectedPercent} exceeded={exceeded} legend />}
        {target !== null && <p className={`ov-budget-summary__diff${exceeded ? ' ov-warning' : ''}`}>{exceeded ? `${money(total.excess)} acima da meta` : `Restam ${money(total.margin)}`}</p>}
        <button type="button" className="ov-link ov-link--action" onClick={onOpen}>Ver orçamento ›</button>
      </>}
  </section>
}

