import { useCallback } from 'react'
import { getFinancialCalendarMonthlyProjection } from '../../api/financialCalendar'
import { OVERDRAFT_OUTLOOK_MONTHS, overdraftOutlook } from './overdraftOutlook'
import { FinancialAmount } from '../FinancialAmount'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { isPositiveAmount, monthTitle } from './overviewText'
import { useLoad } from './useLoad'

/**
 * Saída do cheque especial de UMA conta: o primeiro mês em que o menor saldo projetado fica positivo o mês inteiro, e o maior uso previsto até lá.
 * Os saldos vêm da projeção mensal do servidor; aqui só se escolhe o mês. Conta que não fica negativa no horizonte não mostra o indicador.
 */
export function OverviewOverdraftOutlook({ workspaceId, competence, accountId, refreshKey }: { workspaceId: string; competence: string; accountId: string; refreshKey: number }) {
  const { load } = useLoad(`${workspaceId}|${competence}|${accountId}|${refreshKey}`,
    useCallback((signal: AbortSignal) => getFinancialCalendarMonthlyProjection(workspaceId, competence, OVERDRAFT_OUTLOOK_MONTHS, accountId, signal), [workspaceId, competence, accountId]))
  const label = 'Saída do cheque especial'
  if (load.state === 'loading') return <article className="ov-figure" aria-label={label}><h4 className="ov-label">{label}</h4>
    <LoadingNote>{`Carregando ${label.toLowerCase()}`}</LoadingNote><Skeleton width="min(9rem, 80%)" height="2rem" /></article>
  if (load.state === 'error') return null
  const outlook = overdraftOutlook(load.data.months)
  if (outlook === null) return null
  const chargesIncluded = load.data.months.some(month => isPositiveAmount(month.projectedOverdraftCharges ?? '0.00'))
  return <article className="ov-figure" aria-label={label}>
    <h4 className="ov-label">{label}</h4>
    {outlook.exit
      ? <p className="ov-figure__value ov-figure__value--text">{monthTitle(outlook.exit.month)}</p>
      : <p className="ov-figure__value ov-figure__value--text ov-negative">Não sai em {OVERDRAFT_OUTLOOK_MONTHS} meses</p>}
    <p className="ov-figure__caption">
      {outlook.exit ? 'Positivo o mês inteiro a partir daí · ' : ''}maior uso previsto <FinancialAmount value={outlook.deepest.minimumProjectedBalance} /> em {monthTitle(outlook.deepest.month).toLowerCase()}
    </p>
    <p className="ov-figure__caption">{chargesIncluded ? 'Com juros e IOF estimados do cheque especial' : 'Sem juros e IOF do cheque especial'}</p>
  </article>
}
