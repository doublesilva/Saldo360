import { requestJson } from './apiErrors'
import type { PlanActualScopeChoice } from './planActual'

/** Causa tirada dos registros: valores e contagens acompanham só os códigos que os usam. */
export interface MonthChangeCause {
  code: 'FixedAmount' | 'NewEntry' | 'MissingEntry' | 'EntryAmount' | 'EntryCount' | 'Spread' | (string & {})
  description: string | null
  previous: string | null
  current: string | null
  previousCount: number | null
  currentCount: number | null
}

export interface MonthChange {
  kind: 'Expense' | 'Uncategorized' | 'Income'
  categoryId: string | null
  name: string
  previous: string
  current: string
  /** Atual menos anterior, já calculado no servidor. */
  difference: string
  cause: MonthChangeCause
}

/** Conta fixa que só mudou de data. `side`: o período em que ela aparece; `otherDate` nulo: a deste mês ainda não foi paga. */
export interface MonthDateShift { type: 'Income' | 'Expense'; description: string; amount: string; side: 'Previous' | 'Current'; otherDate: string | null }

export interface MonthChanges {
  state: 'Complete' | 'Partial' | 'Unavailable'
  competence: string
  previousCompetence: string
  from: string
  through: string
  previousFrom: string
  previousThrough: string
  wholeMonths: boolean
  changes: MonthChange[]
  dateShifts: MonthDateShift[]
  reasons: string[]
}

export function getMonthChanges(workspaceId: string, competence: string, scope: PlanActualScopeChoice, signal?: AbortSignal): Promise<MonthChanges> {
  const query = new URLSearchParams({ competence, scope: scope.kind })
  if (scope.kind === 'account' && scope.accountId) query.set('accountId', scope.accountId)
  return requestJson<MonthChanges>(`/api/financial-workspaces/${encodeURIComponent(workspaceId)}/financial-dashboard/month-changes?${query}`,
    { signal, headers: { Accept: 'application/json' } }, { fallback: 'Não foi possível comparar os meses.' }).then(data => {
    if (!data || !Array.isArray(data.changes) || !Array.isArray(data.dateShifts)) throw new Error('Resposta inesperada da comparação dos meses.')
    return data
  })
}
