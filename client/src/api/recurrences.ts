import { CSRF_HEADER, getCsrfToken } from './csrf'
import type { ExpenseNature } from './expenseNature'

export type RecurrenceType = 'Income' | 'Expense'
export type RecurrenceFrequency = 'Weekly' | 'Monthly' | 'Yearly'
export type RecurrenceStatus = 'Active' | 'Paused' | 'Ended' | 'Archived'
export type RecurrenceOrigin = 'Manual' | 'PluggyDetected'
export type PlannedStatus = 'Pending' | 'Realized' | 'Cancelled'

export interface FinancialRecurrence {
  id: string; workspaceId: string; accountId: string | null; creditCardId?: string | null; categoryId: string; type: RecurrenceType; description: string
  amount: string; isEstimated: boolean; frequency: RecurrenceFrequency; interval: number; startDate: string
  endDate: string | null; occurrenceCount: number | null; dayOfMonth: number; status: RecurrenceStatus
  currency: string; createdAt: string; updatedAt: string; archivedAt: string | null
  origin?: RecurrenceOrigin; evidenceCount?: number; detectionConfidence?: string | null; isUserAdjusted?: boolean
  /** Tipo de despesa que cada materialização herda; mudá-lo vale só para as próximas. */
  expenseNature?: ExpenseNature
}
export interface RecurrenceOccurrence { recurrenceId: string; sequence: number; date: string; amount: string; description: string; type: RecurrenceType; isEstimated: boolean; accountId: string | null; creditCardId?: string | null; categoryId: string }
export interface RecurrenceMaterialization { occurrenceNumber: number; scheduledDate: string; plannedTransactionId: string | null; creditCardPurchaseId?: string | null; plannedDate: string | null; amount: string | null; status: PlannedStatus | null }
export interface MaterializationResult { recurrenceId: string; createdCount: number; existingCount: number; items: Array<{ occurrenceNumber: number; scheduledDate: string; plannedTransactionId: string | null; creditCardPurchaseId?: string | null; plannedDate: string | null; amount: string | null; status: PlannedStatus | null; result: string }> }
export interface RecurrenceInput { accountId: string | null; creditCardId?: string | null; categoryId: string; type: RecurrenceType; description: string; amount: string; isEstimated: boolean; frequency: RecurrenceFrequency; interval: number; startDate: string; endDate: string | null; occurrenceCount: number | null; dayOfMonth: number | null; expenseNature?: ExpenseNature }

const headers = { Accept: 'application/json' }
const base = (workspaceId: string, id?: string) => `/api/financial-workspaces/${encodeURIComponent(workspaceId)}/recurrences${id ? `/${encodeURIComponent(id)}` : ''}`
async function problem(response: Response): Promise<Record<string, string[]>> { const body = await response.json().catch(() => ({})) as { errors?: Record<string, string[]>; title?: string }; return body.errors ?? { general: [body.title ?? `Falha na operação (HTTP ${response.status}).`] } }
async function mutate<T>(url: string, method: string, body?: unknown): Promise<T> { const response = await fetch(url, { method, headers: { ...headers, 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() }, body: body === undefined ? undefined : JSON.stringify(body) }); if (!response.ok) { const errors = await problem(response); throw Object.assign(new Error(Object.values(errors).flat()[0] ?? 'Falha na operação.'), { errors, status: response.status }) } return await response.json() as T }

export async function listRecurrences(workspaceId: string, includeArchived = true, signal?: AbortSignal) { const response = await fetch(`${base(workspaceId)}?includeArchived=${includeArchived}`, { signal, headers }); if (!response.ok) throw new Error(`Falha ao carregar recorrências (HTTP ${response.status}).`); return await response.json() as FinancialRecurrence[] }
/** Resumo da tela (F4), calculado no servidor pelo calendário das ocorrências: soma do mês de hoje, vencimentos em 7 dias e a próxima ocorrência de cada ativa. */
export interface RecurrenceSummary {
  today: string; competence: string; activeCount: number; pausedCount: number; expenseInMonth: string; incomeInMonth: string; dueInNextSevenDays: number
  next: Array<{ recurrenceId: string; date: string; amount: string }>
}
export async function getRecurrenceSummary(workspaceId: string, signal?: AbortSignal) { const response = await fetch(`${base(workspaceId)}/summary`, { signal, headers }); if (!response.ok) throw new Error('Não foi possível carregar o resumo das recorrências.'); return response.json() as Promise<RecurrenceSummary> }
export async function createRecurrence(workspaceId: string, input: RecurrenceInput) { return mutate<FinancialRecurrence>(base(workspaceId), 'POST', input) }
export async function updateRecurrence(workspaceId: string, id: string, input: RecurrenceInput) { return mutate<FinancialRecurrence>(base(workspaceId, id), 'PUT', input) }
export async function changeRecurrence(workspaceId: string, id: string, action: 'pause' | 'resume' | 'end') { return mutate<FinancialRecurrence>(`${base(workspaceId, id)}/${action}`, 'POST') }
export async function archiveRecurrence(workspaceId: string, id: string) { const response = await fetch(base(workspaceId, id), { method: 'DELETE', headers: { ...headers, [CSRF_HEADER]: await getCsrfToken() } }); if (!response.ok) throw new Error((await problem(response)).general?.[0] ?? `Falha ao arquivar (HTTP ${response.status}).`); return true }
export async function listOccurrences(workspaceId: string, id: string, from: string, through: string, signal?: AbortSignal) { const response = await fetch(`${base(workspaceId, id)}/occurrences?from=${encodeURIComponent(from)}&through=${encodeURIComponent(through)}`, { signal, headers }); if (!response.ok) throw new Error(`Falha ao carregar ocorrências (HTTP ${response.status}).`); return await response.json() as RecurrenceOccurrence[] }
export async function listMaterializations(workspaceId: string, id: string, from: string, through: string, signal?: AbortSignal) { const response = await fetch(`${base(workspaceId, id)}/materializations?from=${encodeURIComponent(from)}&through=${encodeURIComponent(through)}`, { signal, headers }); if (!response.ok) throw new Error(`Falha ao carregar materializações (HTTP ${response.status}).`); return await response.json() as RecurrenceMaterialization[] }
export async function materializeRecurrence(workspaceId: string, id: string, from: string, through: string) { return mutate<MaterializationResult>(`${base(workspaceId, id)}/materialize`, 'POST', { from, through }) }
export interface CompetenceAmountResult { recurrenceId: string; competence: string; plannedTransactionId: string; dueDate: string; baseAmount: string; adjustedAmount: string; confirmedAmount: string; confirmedAt: string; created: boolean }
/** Define (ou corrige) o valor real confirmado de UMA competência (yyyy-MM). Não altera a recorrência-base nem outras competências, e não paga a obrigação. */
export async function confirmCompetenceAmount(workspaceId: string, id: string, competence: string, amount: string /* decimal canônico, ex.: "748.31" */) { return mutate<CompetenceAmountResult>(`${base(workspaceId, id)}/competences/${encodeURIComponent(competence)}/confirmed-amount`, 'PUT', { amount }) }
export interface BankCandidate { transactionId: string; date: string; amount: string; description: string; status: 'Pending' | 'Posted' }
/** Débitos bancários (pendentes ou efetivados) compatíveis com a competência, para o vínculo manual quando o motor não decidiu com segurança. */
export async function listBankCandidates(workspaceId: string, id: string, competence: string, signal?: AbortSignal) { const response = await fetch(`${base(workspaceId, id)}/competences/${encodeURIComponent(competence)}/bank-candidates`, { signal, headers }); if (!response.ok) throw new Error(`Falha ao carregar os débitos do banco (HTTP ${response.status}).`); return await response.json() as BankCandidate[] }
/** Vincula a competência a uma transação bancária: o valor do banco passa a valer na competência, sem segunda confirmação. */
export async function linkBankTransaction(workspaceId: string, id: string, competence: string, transactionId: string) { return mutate<CompetenceAmountResult>(`${base(workspaceId, id)}/competences/${encodeURIComponent(competence)}/bank-link`, 'POST', { transactionId }) }
export interface ReviewCandidate { transactionId: string; date: string; amount: string; description: string; accountName: string }
/** Movimentações lançadas que podem quitar uma competência fechada "a revisar" (qualquer conta, as da despesa primeiro; janela de vencimento; valor a até 10%). */
export async function listReviewCandidates(workspaceId: string, id: string, competence: string, signal?: AbortSignal): Promise<ReviewCandidate[]> {
  const response = await fetch(`${base(workspaceId, id)}/competences/${encodeURIComponent(competence)}/review-candidates`, { signal, headers })
  if (!response.ok) throw new Error(`Falha ao carregar as movimentações (HTTP ${response.status}).`)
  return await response.json() as ReviewCandidate[]
}
async function reviewAction(url: string, body?: unknown): Promise<void> {
  const response = await fetch(url, { method: 'POST', headers: { ...headers, 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() }, body: JSON.stringify(body ?? {}) })
  if (!response.ok) throw new Error(Object.values(await problem(response)).flat()[0] ?? `Falha na operação (HTTP ${response.status}).`)
}
/** Quita a competência fechada "a revisar" com a movimentação escolhida. Nada é criado além do vínculo, que pode ser desfeito. */
export async function settleReview(workspaceId: string, id: string, competence: string, transactionId: string) {
  return reviewAction(`${base(workspaceId, id)}/competences/${encodeURIComponent(competence)}/settle`, { transactionId })
}
/** Desfaz a quitação de uma competência fechada: ela volta a "a revisar" e o mesmo par nunca é refeito automaticamente. */
export async function unsettleReview(workspaceId: string, id: string, competence: string) {
  return reviewAction(`${base(workspaceId, id)}/competences/${encodeURIComponent(competence)}/unsettle`)
}
