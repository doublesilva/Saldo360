import { useCallback, useMemo } from 'react'
import { getFinancialCalendarMonthlyProjection } from '../../api/financialCalendar'
import { OVERDRAFT_OUTLOOK_MONTHS, overdraftOutlook, type OverdraftOutlook } from './overdraftOutlook'
import { isPositiveAmount } from './overviewText'
import { useLoad } from './useLoad'

/** `none`: não se aplica (consolidado, outro mês), falhou ou a conta não fica negativa no horizonte. `chargesIncluded`: a projeção já soma juros e IOF estimados. */
export type OutlookLoad = { state: 'none' } | { state: 'loading' } | { state: 'ready'; outlook: OverdraftOutlook; chargesIncluded: boolean }

/** Saída do cheque especial de UMA conta no mês corrente. Os saldos vêm da projeção mensal do servidor; aqui só se escolhe o mês. `accountId` nulo não consulta. */
export function useOverdraftOutlook(workspaceId: string, competence: string, accountId: string | null, refreshKey: number): OutlookLoad {
  const { load } = useLoad(`${workspaceId}|${competence}|${accountId}|${refreshKey}`,
    useCallback((signal: AbortSignal) => getFinancialCalendarMonthlyProjection(workspaceId, competence, OVERDRAFT_OUTLOOK_MONTHS, accountId ?? undefined, signal), [workspaceId, competence, accountId]), accountId !== null)
  return useMemo(() => {
    if (accountId === null || load.state === 'error') return { state: 'none' }
    if (load.state === 'loading') return { state: 'loading' }
    const outlook = overdraftOutlook(load.data.months)
    return outlook === null ? { state: 'none' }
      : { state: 'ready', outlook, chargesIncluded: load.data.months.some(month => isPositiveAmount(month.projectedOverdraftCharges ?? '0.00')) }
  }, [accountId, load])
}
