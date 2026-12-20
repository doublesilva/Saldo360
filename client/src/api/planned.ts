import type { CategoryType } from './categories'
import type { ExpenseNature } from './expenseNature'
import { CSRF_HEADER, getCsrfToken } from './csrf'
import type { FinancialTransaction, TransactionReference } from './transactions'

export const PLANNED_DESCRIPTION_MAX_LENGTH = 200
export const PLANNED_PAGE_SIZE = 20

/**
 * Situação derivada pela API: Cancelled se cancelada; Realized se há lançamento efetivo ativo vinculado;
 * senão Pending. Cancelar o lançamento efetivo volta a previsão a Pending.
 */
export type PlannedStatus = 'Pending' | 'Realized' | 'Cancelled'

/**
 * Situação decidida pelo servidor com a regra da Agenda: conta vencida com o débito já no banco é BankScheduled, não Overdue; trazida por fatura ou parcela de dívida não vence por si.
 */
export type PlannedSituation = 'Pending' | 'Overdue' | 'BankScheduled' | 'NeedsReview' | 'ReplacedByInvoice' | 'ReplacedByDebt' | 'Realized' | 'Cancelled'

export const plannedSituationLabels: Record<PlannedSituation, string> = {
  Pending: 'Pendente', Overdue: 'Vencida', BankScheduled: 'Débito já no banco', NeedsReview: 'A revisar',
  ReplacedByInvoice: 'Incluída em fatura', ReplacedByDebt: 'Incluída em dívida', Realized: 'Realizada', Cancelled: 'Cancelada',
}

/**
 * Lançamento que realiza a previsão: valor e data efetivos, separados dos previstos. amount em texto exato.
 * bankSettlement = débito importado do banco vinculado à previsão (quitação), não um lançamento criado ao realizar.
 */
export interface PlannedRealization {
  transactionId: string
  amount: string
  transactionDate: string
  bankSettlement?: boolean
}

/** Débito importado do banco, ainda sem vínculo, que pode ser o pagamento de uma previsão pendente. amount em texto exato. */
export interface SettlementCandidate {
  transactionId: string
  transactionDate: string
  description: string
  amount: string
}

/**
 * Receita ou despesa prevista única: valor esperado para dueDate. Não entra no saldo até ser realizada (o que cria
 * um lançamento efetivo vinculado). amount e dueDate são sempre os PREVISTOS, em texto exato ("1234.56"): só são
 * formatados, nunca convertidos para number. currentAmount é o valor que vale hoje (o confirmado, se houver), igual ao da Agenda; a situação
 * também vem pronta, sem comparar datas na tela.
 */
export interface PlannedTransaction {
  id: string
  type: CategoryType
  amount: string
  /** Data prevista, "yyyy-MM-dd", sem horário. Pode ser futura. */
  dueDate: string
  description: string
  account: TransactionReference
  category: TransactionReference
  status: PlannedStatus
  realization: PlannedRealization | null
  isCancelled: boolean
  currency: string
  createdAt: string
  updatedAt: string | null
  cancelledAt: string | null
  /** Tipo de despesa (fixa/variável/não definida); a realização herda esta classificação. Receita é sempre "Undefined". */
  expenseNature?: ExpenseNature
  currentAmount: string
  situation: PlannedSituation
  /** Data do débito no banco quando a situação é BankScheduled. */
  bankScheduledDate?: string | null
}

export interface PlannedPage {
  items: PlannedTransaction[]
  page: number
  pageSize: number
  totalCount: number
}

/** Corpo de criação/edição. amount vai como texto decimal exato ("1234.56"). */
export interface PlannedInput {
  accountId: string
  categoryId: string
  type: CategoryType
  description: string
  amount: string
  dueDate: string
  /** Só despesa; omitido = "Não definida". */
  expenseNature?: ExpenseNature
}

/** O período (from/to) se aplica à data prevista. Por padrão só pendentes. */
export interface PlannedFilters {
  from: string
  to: string
  accountId: string
  categoryId: string
  type: CategoryType | ''
  expenseNature: ExpenseNature | ''
  includeRealized: boolean
  includeCancelled: boolean
}

export const emptyPlannedFilters: PlannedFilters = {
  from: '',
  to: '',
  accountId: '',
  categoryId: '',
  type: '',
  expenseNature: '',
  includeRealized: false,
  includeCancelled: false,
}

/** Corpo da realização: só valor e data efetivos (texto exato e "yyyy-MM-dd"). */
export interface RealizeInput {
  amount: string
  transactionDate: string
}

export type RealizeResult =
  | { ok: true; transaction: FinancialTransaction; created: boolean }
  | { ok: false; errors: Record<string, string[]> }

export type SavePlannedResult = { ok: true; planned: PlannedTransaction } | { ok: false; errors: Record<string, string[]> }

const jsonHeaders = { Accept: 'application/json' }

function plannedUrl(workspaceId: string, plannedId?: string): string {
  const base = `/api/financial-workspaces/${encodeURIComponent(workspaceId)}/planned-transactions`
  return plannedId ? `${base}/${encodeURIComponent(plannedId)}` : base
}

export async function listPlanned(
  workspaceId: string,
  filters: PlannedFilters,
  page: number,
  signal?: AbortSignal,
  pageSize = PLANNED_PAGE_SIZE,
): Promise<PlannedPage> {
  const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
  if (filters.from) query.set('from', filters.from)
  if (filters.to) query.set('to', filters.to)
  if (filters.accountId) query.set('accountId', filters.accountId)
  if (filters.categoryId) query.set('categoryId', filters.categoryId)
  if (filters.type) query.set('type', filters.type)
  if (filters.expenseNature) query.set('expenseNature', filters.expenseNature)
  if (filters.includeRealized) query.set('includeRealized', 'true')
  if (filters.includeCancelled) query.set('includeCancelled', 'true')

  const response = await fetch(`${plannedUrl(workspaceId)}?${query}`, { signal, headers: jsonHeaders })
  if (response.status === 400) {
    const problem = (await response.json().catch(() => ({}))) as { errors?: Record<string, string[]> }
    throw new Error(Object.values(problem.errors ?? {}).flat()[0] ?? 'Filtros inválidos.')
  }
  if (!response.ok) throw new Error(`Falha ao carregar as previsões (HTTP ${response.status}).`)
  return (await response.json()) as PlannedPage
}

/** Uma previsão (inclusive realizada ou cancelada), carregada para exibição/edição. */
export async function getPlanned(workspaceId: string, id: string, signal?: AbortSignal): Promise<PlannedTransaction> {
  const response = await fetch(plannedUrl(workspaceId, id), { signal, headers: jsonHeaders })
  if (!response.ok) throw new Error(`Falha ao carregar a previsão (HTTP ${response.status}).`)
  return (await response.json()) as PlannedTransaction
}

async function write(method: 'POST' | 'PUT', url: string, body: unknown, expected: number): Promise<SavePlannedResult> {
  const response = await fetch(url, {
    method,
    headers: { ...jsonHeaders, 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() },
    body: body === undefined ? undefined : JSON.stringify(body),
  })

  if (response.status === expected) return { ok: true, planned: (await response.json()) as PlannedTransaction }
  if (response.status === 400) {
    const problem = (await response.json().catch(() => ({}))) as { errors?: Record<string, string[]> }
    if (problem.errors) return { ok: false, errors: problem.errors }
  }
  if (response.status === 409) {
    const problem = (await response.json().catch(() => ({}))) as { title?: string }
    return { ok: false, errors: { form: [problem.title ?? 'Previsão cancelada não pode ser editada.'] } }
  }
  if (response.status === 404) throw new Error('Previsão ou orçamento não encontrado.')
  throw new Error(`Falha ao salvar a previsão (HTTP ${response.status}).`)
}

export function createPlanned(workspaceId: string, input: PlannedInput): Promise<SavePlannedResult> {
  return write('POST', plannedUrl(workspaceId), input, 201)
}

export function updatePlanned(workspaceId: string, id: string, input: PlannedInput): Promise<SavePlannedResult> {
  return write('PUT', plannedUrl(workspaceId, id), input, 200)
}

/** Cancela sem excluir; repetir é seguro (idempotente). */
export function cancelPlanned(workspaceId: string, id: string): Promise<SavePlannedResult> {
  return write('POST', `${plannedUrl(workspaceId, id)}/cancel`, undefined, 200)
}

/** Débitos importados que podem já ser o pagamento desta previsão (consultado antes de realizar). */
export async function listSettlementCandidates(workspaceId: string, id: string, signal?: AbortSignal): Promise<SettlementCandidate[]> {
  const response = await fetch(`${plannedUrl(workspaceId, id)}/settlement-candidates`, { signal, headers: jsonHeaders })
  if (!response.ok) throw new Error(`Falha ao verificar débitos importados (HTTP ${response.status}).`)
  return ((await response.json()) as { items: SettlementCandidate[] }).items
}

/** Vincula o débito importado à previsão como quitação: nenhum lançamento novo é criado. */
export function settlePlanned(workspaceId: string, id: string, transactionId: string): Promise<SavePlannedResult> {
  return write('POST', `${plannedUrl(workspaceId, id)}/settle`, { transactionId }, 200)
}

/** Desfaz o vínculo com o débito importado: a previsão volta a pendente; o débito não muda. */
export function unsettlePlanned(workspaceId: string, id: string): Promise<SavePlannedResult> {
  return write('POST', `${plannedUrl(workspaceId, id)}/unsettle`, {}, 200)
}

/**
 * Realiza a previsão: cria um lançamento efetivo vinculado com o valor e a data informados. 201 = criado; 200 =
 * repetição com os mesmos dados (devolve o existente). 409 (cancelada ou já realizada com outros dados) e 400
 * viram erros para exibir.
 */
export async function realizePlanned(workspaceId: string, id: string, input: RealizeInput): Promise<RealizeResult> {
  const response = await fetch(`${plannedUrl(workspaceId, id)}/realize`, {
    method: 'POST',
    headers: { ...jsonHeaders, 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() },
    body: JSON.stringify(input),
  })

  if (response.status === 201 || response.status === 200) {
    return { ok: true, transaction: (await response.json()) as FinancialTransaction, created: response.status === 201 }
  }
  if (response.status === 400) {
    const problem = (await response.json().catch(() => ({}))) as { errors?: Record<string, string[]> }
    if (problem.errors) return { ok: false, errors: problem.errors }
  }
  if (response.status === 409) {
    const problem = (await response.json().catch(() => ({}))) as { title?: string }
    return { ok: false, errors: { form: [problem.title ?? 'Não foi possível realizar a previsão.'] } }
  }
  if (response.status === 404) throw new Error('Previsão ou orçamento não encontrado.')
  throw new Error(`Falha ao realizar a previsão (HTTP ${response.status}).`)
}
