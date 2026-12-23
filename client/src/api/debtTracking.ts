import { CSRF_HEADER, getCsrfToken } from './csrf'
import { requestJson } from './apiErrors'
import type { FinancialDebt } from './debts'

/** Recorrência que parece ser um financiamento e ainda não tem o contrato cadastrado. */
export interface TrackingSuggestion {
  recurrenceId: string
  description: string
  accountId: string
  accountName: string
  categoryPath: string
  amount: string
  isEstimated: boolean
  occurrenceCount: number | null
}

/** O contrato: o que a recorrência não sabe. `paidInstallmentCount` vale até hoje. */
export interface TrackedContract {
  name: string
  description: string | null
  debtType: string
  lenderName: string | null
  originalPrincipal: string
  outstandingBalance: string | null
  balanceReferenceDate: string | null
  contractDate: string
  installmentCount: number
  paidInstallmentCount: number
  interestRate: string | null
  interestRatePeriod: string | null
}

const base = (workspaceId: string) => `/api/financial-workspaces/${encodeURIComponent(workspaceId)}/debts`

async function send(url: string, method: 'POST' | 'PUT', body: unknown): Promise<FinancialDebt> {
  return requestJson<FinancialDebt>(url, {
    method,
    headers: { Accept: 'application/json', 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() },
    body: JSON.stringify(body),
  }, { resultUncertainOnTimeout: true, fallback: 'Não foi possível salvar a dívida.' })
}

export const listTrackingSuggestions = (workspaceId: string, signal?: AbortSignal) =>
  requestJson<TrackingSuggestion[]>(`${base(workspaceId)}/tracking-suggestions`, { signal, headers: { Accept: 'application/json' } }, { fallback: 'Não foi possível carregar as sugestões.' })

export const trackRecurrence = (workspaceId: string, recurrenceId: string, contract: TrackedContract) =>
  send(`${base(workspaceId)}/track`, 'POST', { recurrenceId, ...contract })

export const updateTrackedDebt = (workspaceId: string, debt: FinancialDebt, contract: TrackedContract) =>
  send(`${base(workspaceId)}/${encodeURIComponent(debt.id)}`, 'PUT', {
    ...contract, responsibleAccountId: debt.responsibleAccountId, outstandingPrincipal: debt.outstandingPrincipal, firstDueDate: debt.firstDueDate, amortizationMethod: debt.amortizationMethod,
  })
