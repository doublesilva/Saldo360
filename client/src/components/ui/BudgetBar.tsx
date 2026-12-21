import type { CSSProperties } from 'react'
import { isNegativeDecimal, subtractMoneyDecimal } from '../../money'
import { isZeroAmount, money, percentNow, percentText } from '../overview/overviewText'

const part = (value: string) => ({ '--bar-part': value }) as CSSProperties

/**
 * Barra de orçamento: o realizado (cheio) e o que ainda está previsto (claro) contra a meta. Quando o projetado passa da meta, a barra inteira vale o projetado e
 * o trecho depois da meta fica em atenção, com um corte na posição da meta. Valores e percentual chegam prontos do servidor; as proporções são resolvidas pelo CSS.
 * Sem meta (ou com valores que não cabem numa barra) fica só o trilho, e o texto ao lado continua dizendo o consumo.
 */
export function BudgetBar({ label, realized, projected, target, percent, exceeded, valueText, legend = false }: {
  label: string; realized: string; projected: string; target: string | null; percent: string | null; exceeded: boolean; valueText?: string; legend?: boolean
}) {
  const whole = target === null ? null : exceeded ? projected : target
  const drawable = target !== null && whole !== null && !isZeroAmount(whole) && ![realized, projected, target].some(isNegativeDecimal)
  const pending = subtractMoneyDecimal(projected, realized)
  // Com o realizado já além da meta, o previsto fica todo na parte do excesso: o valor continua na legenda, sem uma cor que não está na barra.
  const pendingVisible = drawable && !isNegativeDecimal(subtractMoneyDecimal(target, realized)) && target !== realized
  return <>
    <div className="budget-bar" style={drawable ? { '--bar-whole': whole } as CSSProperties : undefined} role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={100}
      aria-valuenow={drawable ? percentNow(percent) : 0} aria-valuetext={valueText ?? `${percentText(percent) ?? 'sem percentual'} da meta`}>
      {drawable && <>
        <span className="budget-bar__projected" style={part(projected)} />
        <span className="budget-bar__realized" style={part(realized)} />
        {exceeded && <span className="budget-bar__over" style={part(target)} />}
      </>}
    </div>
    {legend && drawable && <ul className="budget-bar__legend" aria-label="Composição da barra">
      <li><i className="budget-bar__realized" />Realizado {money(realized)}</li>
      {!isNegativeDecimal(pending) && !isZeroAmount(pending) && <li>{pendingVisible && <i className="budget-bar__projected" />}Ainda previsto {money(pending)}</li>}
      {exceeded && <li><i className="budget-bar__over" />Acima da meta</li>}
    </ul>}
  </>
}
