import type { FinancialGoal, ReserveBase } from '../../api/goals'
import { formatMonthYear } from '../../dates'
import { formatBrlDecimal } from '../../money'
import { reserveReason, type CreditCost } from './goalText'

const monthsText = (months: number) => `${months} ${months === 1 ? 'mês' : 'meses'}`

/** FINUX-64: de onde vem a meta em meses. Só vale para objetivo aberto; o encerrado guarda o valor do dia. */
export function ReserveBasisLine({ goal, base }: { goal: FinancialGoal; base: ReserveBase | null }) {
  if (goal.targetMonths == null) return null
  if (goal.targetBasis === 'Current' && base?.monthlyAverage) return <p className="meta">Meta de {monthsText(goal.targetMonths)} × {formatBrlDecimal(base.monthlyAverage)} de despesa essencial por mês.</p>
  if (goal.targetBasis === 'Saved') return <p className="meta">Meta de {monthsText(goal.targetMonths)} de despesa essencial, com o último valor salvo. {reserveReason(goal.targetBasisReason)}</p>
  return <p className="meta">Meta de {monthsText(goal.targetMonths)} de despesa essencial.</p>
}

export function CreditCostNote({ cost }: { cost: CreditCost }) {
  if (cost === null) return null
  if (cost === 'unknown') return <p className="notice">A conta principal está com saldo negativo, mas o custo do crédito não pôde ser calculado. Confira a taxa do cheque especial em Configurações.</p>
  return <p className="notice">O cheque especial custa <strong>{formatBrlDecimal(cost.total)}</strong> em juros e IOF neste mês{cost.accounts.length > 0 && ` (${cost.accounts.join(', ')})`}. Compare com o que a reserva rende.</p>
}

/** A base visível: a média e os três meses que a formam, com o caminho para mudar as categorias. */
export function ReserveBaseDetails({ goal, base, onChooseEssentials }: { goal: FinancialGoal; base: ReserveBase | null; onChooseEssentials?: () => void }) {
  if (goal.goalType !== 'EmergencyFund') return null
  return <section className="goal-reserve-base" aria-labelledby="goal-reserve-base-title">
    <h4 id="goal-reserve-base-title">Base de despesas essenciais</h4>
    {base?.monthlyAverage ? <>
      <p>Média de {formatBrlDecimal(base.monthlyAverage)} por mês, nos três últimos meses fechados.</p>
      <ul>{base.months.map(month => <li key={month.competence}><span>{formatMonthYear(`${month.competence}-01`)}</span><span>{formatBrlDecimal(month.total)}</span></li>)}</ul>
      {base.state === 'Partial' && <p className="meta">Há despesas sem categoria nesses meses: a média pode ser maior.</p>}
      {goal.targetMonths != null && goal.targetBasis === 'Current' && <p className="meta">A meta acompanha essa média. Se ela subir, o percentual pode cair sem nenhuma retirada.</p>}
    </> : <p className="meta">{reserveReason(base?.reasons[0])}</p>}
    {onChooseEssentials && <button type="button" onClick={onChooseEssentials}>Escolher despesas essenciais</button>}
  </section>
}
