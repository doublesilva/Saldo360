import { CSRF_HEADER, getCsrfToken } from './csrf'

export type PlanningScenarioStatus = 'Active' | 'Archived'
export type RecoveryStatus = 'NotConfigured' | 'NoNegativeBalance' | 'Recovering' | 'Stable' | 'Worsening' | 'Recovered' | 'IncompleteProjection'

export interface PlanningScenario { id: string; workspaceId: string; recoveryAccountId: string | null; name: string; description: string | null; startMonth: string; months: number; status: PlanningScenarioStatus; createdAt: string; updatedAt: string; archivedAt: string | null }
export interface PlanningParameter { id: string; workspaceId: string; scenarioId: string; competence: string; expectedAdditionalIncome: string; expectedAdditionalExpense: string; contingencyReserve: string; recoveryTargetPercentage: string; notes: string | null; adjustmentAccountId: string | null }
/** `otherImpact`: o que muda o saldo e não é receita nem despesa listada (transferências, exceto o repasse PJ → PF, que é receita da PF). */
export interface TargetAccountMonth { opening: string; income: string; expense: string; closing: string; otherImpact: string; recoveryDeviation: string | null }
export interface PlanningProjectionMonth {
  competence: string; openingBalance: string | null; realizedIncome: string; realizedExpense: string; pendingIncome: string; pendingExpense: string; creditCardOutstanding: string; baseClosingBalance: string | null; additionalIncome: string; additionalExpense: string; cumulativeAdjustment: string; scenarioClosingBalance: string | null; contingencyReserve: string; plannedAvailable: string | null; projectionComplete: boolean; usesBaseProjectionOnly: boolean; hasUnallocatedObligations: boolean; recoveryTargetPercentage: string; recoveryAccountId: string | null; openingNegativeBalance: string | null; closingNegativeBalance: string | null; projectedRecovery: string | null; cumulativeRecovery: string | null; recoveryCapacity: string | null; recoveryTarget: string | null; uncommittedMargin: string | null; remainingNegativeBalance: string | null; recoveryStatus: RecoveryStatus; recoveryProjectionComplete: boolean
  /** T14.1: recuperação da CONTA-ALVO. Ajustes só a alteram quando atribuídos a ela; sem eles os campos Base* coincidem com os do cenário. */
  targetAdjustment: string; targetCumulativeAdjustment: string; unattributedAdjustment: string
  targetOpeningBalance: string | null; targetClosingBalance: string | null; targetBaseClosingBalance: string | null
  targetRealizedIncome: string; targetRealizedExpense: string; targetPendingIncome: string; targetPendingExpense: string
  baseClosingNegativeBalance: string | null; baseProjectedRecovery: string | null; contractedLimit: string | null
  recoveryDeviation: string | null; officialRecoveryTarget: string | null; recoveryTargetSource: 'Official' | 'BaseProjection' | 'None'
  /** Mês da conta-alvo já somado pelo servidor, com e sem os ajustes do cenário; nulo sem projeção confiável da conta. */
  targetSimulated: TargetAccountMonth | null; targetBase: TargetAccountMonth | null
}
export interface PlanningProjection { scenarioId: string; from: string; months: number; items: PlanningProjectionMonth[] }

const jsonHeaders = { Accept: 'application/json' }
const base = (workspaceId: string, id?: string) => `/api/financial-workspaces/${encodeURIComponent(workspaceId)}/planning-scenarios${id ? `/${encodeURIComponent(id)}` : ''}`
async function problem(response: Response): Promise<Record<string, string[]>> { const body = await response.json().catch(() => ({})) as { errors?: Record<string, string[]>; title?: string }; return body.errors ?? { general: [body.title ?? `Falha na operação (HTTP ${response.status}).`] } }
async function mutate<T>(url: string, method: 'POST' | 'PUT' | 'DELETE', body?: unknown): Promise<T> { const response = await fetch(url, { method, headers: { ...jsonHeaders, 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() }, body: body === undefined ? undefined : JSON.stringify(body) }); if (!response.ok) { const errors = await problem(response); throw Object.assign(new Error(Object.values(errors).flat()[0] ?? 'Falha na operação.'), { errors }) } return response.status === 204 ? undefined as T : await response.json() as T }
export async function listPlanningScenarios(workspaceId: string, includeArchived = true, signal?: AbortSignal) { const response = await fetch(`${base(workspaceId)}?includeArchived=${includeArchived}`, { signal, headers: jsonHeaders }); if (!response.ok) throw new Error(`Falha ao carregar cenários (HTTP ${response.status}).`); return await response.json() as PlanningScenario[] }
export type PlanningScenarioInput = { name: string; description: string | null; startMonth: string; months: number; recoveryAccountId: string | null }
export function createPlanningScenario(workspaceId: string, input: PlanningScenarioInput) { return mutate<PlanningScenario>(base(workspaceId), 'POST', input) }
export function updatePlanningScenario(workspaceId: string, id: string, input: PlanningScenarioInput) { return mutate<PlanningScenario>(base(workspaceId, id), 'PUT', input) }
export function archivePlanningScenario(workspaceId: string, id: string) { return mutate<PlanningScenario>(base(workspaceId, id), 'DELETE') }
export async function listPlanningParameters(workspaceId: string, id: string, signal?: AbortSignal) { const response = await fetch(`${base(workspaceId, id)}/parameters`, { signal, headers: jsonHeaders }); if (!response.ok) throw new Error(`Falha ao carregar parâmetros (HTTP ${response.status}).`); return await response.json() as PlanningParameter[] }
export function upsertPlanningParameter(workspaceId: string, id: string, competence: string, input: Omit<PlanningParameter, 'id' | 'workspaceId' | 'scenarioId' | 'competence'>) { return mutate<PlanningParameter>(`${base(workspaceId, id)}/parameters/${competence}`, 'PUT', input) }
export async function getPlanningProjection(workspaceId: string, id: string, signal?: AbortSignal) { const response = await fetch(`${base(workspaceId, id)}/projection`, { signal, headers: jsonHeaders }); if (!response.ok) throw new Error(`Falha ao carregar projeção (HTTP ${response.status}).`); return await response.json() as PlanningProjection }
