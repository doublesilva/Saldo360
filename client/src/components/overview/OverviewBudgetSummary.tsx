import type { CSSProperties } from 'react'
import { Tag } from '../ui/Tag'
import type { BudgetControl } from '../../api/overview'
import { isNegativeDecimal, subtractMoneyDecimal } from '../../money'
import { Icon } from '../Icon'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { isZeroAmount, money, percentNow, percentText } from './overviewText'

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
        {target !== null && <BudgetBar realized={total.realized} projected={total.projected} target={target} percent={total.projectedPercent} exceeded={exceeded} />}
        {target !== null && <p className={`ov-budget-summary__diff${exceeded ? ' ov-warning' : ''}`}>{exceeded ? `${money(total.excess)} acima da meta` : `Restam ${money(total.margin)}`}</p>}
        <button type="button" className="ov-link ov-link--action" onClick={onOpen}>Ver orçamento ›</button>
      </>}
  </section>
}

/** A barra inteira vale o maior entre a meta e o projetado. As proporções são resolvidas pelo CSS a partir dos valores do servidor. */
function BudgetBar({ realized, projected, target, percent, exceeded }: { realized: string; projected: string; target: string; percent: string | null; exceeded: boolean }) {
  const whole = exceeded ? projected : target
  if (isZeroAmount(whole) || [realized, projected, target].some(isNegativeDecimal)) return null
  const part = (value: string) => ({ '--ov-part': value }) as CSSProperties
  const pending = subtractMoneyDecimal(projected, realized)
  // Com o realizado já além da meta, o previsto fica todo na parte do excesso: o valor continua, sem uma cor que não está na barra.
  const pendingVisible = !isNegativeDecimal(subtractMoneyDecimal(target, realized)) && target !== realized
  return <>
    <div className="ov-budget-bar" style={{ '--ov-whole': whole } as CSSProperties} role="progressbar" aria-label="Total previsto do orçamento PF" aria-valuemin={0} aria-valuemax={100}
      aria-valuenow={percentNow(percent)} aria-valuetext={`${percentText(percent) ?? 'sem percentual'} da meta`}>
      <span className="ov-budget-bar__projected" style={part(projected)} />
      <span className="ov-budget-bar__realized" style={part(realized)} />
      {exceeded && <span className="ov-budget-bar__over" style={part(target)} />}
    </div>
    <ul className="ov-legend" aria-label="Composição da barra">
      <li><i className="ov-budget-bar__realized" />Realizado {money(realized)}</li>
      {!isNegativeDecimal(pending) && !isZeroAmount(pending) && <li>{pendingVisible && <i className="ov-budget-bar__projected" />}Ainda previsto {money(pending)}</li>}
      {exceeded && <li><i className="ov-budget-bar__over" />Acima da meta</li>}
    </ul>
  </>
}
