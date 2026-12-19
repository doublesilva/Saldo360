import { useCallback, useMemo } from 'react'
import { getOverdraftOutlook } from '../../api/monthlyPlan'
import type { ReadyOutlook } from './outlookText'
import { useLoad } from './useLoad'

/** `none`: não se aplica (consolidado, outro mês), falhou ou a conta não usa o cheque especial no horizonte. */
export type OutlookLoad = { state: 'none' } | { state: 'loading' } | { state: 'ready'; outlook: ReadyOutlook }

/** Saída do cheque especial de UMA conta, do mês corrente em diante. Os dois cenários vêm calculados do servidor. `accountId` nulo não consulta. */
export function useOverdraftOutlook(workspaceId: string, competence: string, accountId: string | null, refreshKey: number): OutlookLoad {
  const { load } = useLoad(`${workspaceId}|${competence}|${accountId}|${refreshKey}`,
    useCallback((signal: AbortSignal) => getOverdraftOutlook(workspaceId, accountId ?? '', signal), [workspaceId, accountId]), accountId !== null)
  return useMemo(() => {
    if (accountId === null || load.state === 'error') return { state: 'none' }
    if (load.state === 'loading') return { state: 'loading' }
    const { known } = load.data
    return known ? { state: 'ready', outlook: { ...load.data, known } } : { state: 'none' }
  }, [accountId, load])
}
