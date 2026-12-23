import { CSRF_HEADER, getCsrfToken } from './csrf'
import { requestJson } from './apiErrors'
import type { PlanActualScope, PlanCards, PlanCoverage, PlanIndicator } from './planActual'

/**
 * T10.2: planejamento mensal. Todo valor chega do backend como texto decimal exato e nenhuma fórmula financeira (totais, dias úteis, valor por hora,
 * risco, cobertura) roda no navegador: aqui só há tipos e chamadas. O plano é META do orçamento, nunca uma movimentação.
 */
export type PlanLineKind = 'Income' | 'Expense' | 'Transfer'
export type PlanLineNature = 'Recurring' | 'Fixed' | 'Variable' | 'Extraordinary' | 'Reserve'
export type PlanScopeKind = 'primary' | 'all' | 'account'
export interface PlanScopeChoice { kind: PlanScopeKind; accountId?: string }

export interface PlanHourly { hourlyRate: string; hoursPerDay: string; billableDays: number; businessDays: number; exceedsCalendar: boolean }
export interface PlanLine {
  id: string; competence: string; kind: PlanLineKind; nature: PlanLineNature | null; description: string
  accountId: string | null; accountName: string | null; accountScope: string | null; accountActive: boolean
  destinationAccountId: string | null; destinationAccountName: string | null; categoryId: string | null; categoryName: string | null
  originalAmount: string; amount: string; difference: string; revised: boolean; expectedDate: string | null; hourly: PlanHourly | null; updatedAt: string
}
/** Consumo de uma meta, igual ao da página Orçamento: `consumed` = `realized` + `cardCommitted`; `projected` = `consumed` + `committed`. Disponível, excedido, percentual e `status` são do projetado. */
export interface LimitExecution { realized: string; committed: string; cardCommitted: string; consumed: string; projected: string; available: string; exceeded: string; percent: string | null; status: string; consumedStatus: string }
/** Meta do Orçamento que não é de categoria. Só consulta: definir, rever ou remover é na página Orçamento. */
export interface BudgetGoal { targetId: string; target: 'FixedExpenses' | 'AllCards'; amount: string; execution: LimitExecution }
export interface CategoryLimit {
  targetId: string; categoryId: string; categoryName: string; amount: string; originalAmount: string | null; revised: boolean
  itemizedAmount: string; itemizedAboveLimit: boolean; execution: LimitExecution | null
}
export interface PlanTotals {
  income: string | null; incomeLines: number; expense: string | null; expenseLines: number; reserve: string; reserveLines: number; result: string | null
  limitCount: number; transferCount: number; transfersOut: string; transfersIn: string; incomeSource: string | null; expenseSource: string | null
}
export interface PlanPendency { code: string; count: number }
export interface MonthlyExecution { income: PlanIndicator; consumption: PlanIndicator; cards: PlanCards; coverage: PlanCoverage; snapshotConsistent: boolean }
export interface MonthlyPlan {
  competence: string; asOf: string; periodKind: 'Past' | 'Current' | 'Future'; scope: PlanActualScope; hasPlan: boolean; planned: PlanTotals
  lines: PlanLine[]; categoryLimits: CategoryLimit[]; budgetGoals: BudgetGoal[]; execution: MonthlyExecution; businessDays: number; pendencies: PlanPendency[]
}
export interface PlanHistoryEntry {
  id: string; competence: string; subject: 'Line' | 'CategoryLimit'; subjectId: string; action: 'Created' | 'Revised' | 'Removed' | 'Restored' | 'Copied'
  label: string; previousAmount: string | null; newAmount: string | null; note: string | null; userId: string; at: string
}
export interface NonWorkingDay { id: string; date: string; kind: 'Holiday' | 'NonWorking'; description: string; weekend: boolean; /** O sistema já o conhece como feriado: não muda a contagem. */ systemHoliday?: boolean }
export interface SystemHoliday { date: string; description: string; weekend: boolean }
export interface WorkingDays { competence: string; calendarDays: number; weekdays: number; nonWorkingWeekdays: number; businessDays: number; nonWorkingDays: NonWorkingDay[]; systemHolidays: SystemHoliday[] }
export interface HourlyIncomePreview { competence: string; hourlyRate: string; hoursPerDay: string; billableDays: number; businessDays: number; amount: string }
export interface CopyResult { fromCompetence: string; toCompetence: string; linesCopied: number; linesSkipped: number; recalculatedHourlyLines: string[] }

/** Os estados do veredito da Visão Geral. */
export type CoverageState = 'Covered' | 'CoveredWithCredit' | 'Insufficient' | 'Unavailable'
export type RiskLevel = 'High' | 'Medium' | 'Unknown' | 'Low'
export interface PlanMonth {
  competence: string; periodKind: 'Past' | 'Current' | 'Future'; plannedIncome: string | null; plannedIncomeSource: string | null; projectedIncome: string; realizedIncome: string
  plannedExpense: string | null; plannedExpenseSource: string | null; projectedExpense: string; realizedExpense: string; plannedReserve: string | null
  plannedResult: string | null; projectedResult: string; realizedResult: string; knownObligations: string; closingBalance: string | null
  /** Variação do saldo no mês e limite usado no fim dele (nulo com todas as contas somadas). */ balanceChange?: string | null; overdraftUsed?: string | null
  minimumProjectedBalance: string | null
  firstNegativeProjectedDate: string | null; balanceStatus: string; risk: RiskLevel; riskReasons: string[]
  coverage: { dataComplete: boolean; obligationsCoverage: CoverageState; reasons: string[]; /** Todas as contas: a que decidiu o estado. */ accountName?: string | null }
}
/** PROJ-01: projeção integrada das contas PJ e PF. Cada valor é calculado pelo backend; o navegador só apresenta. */
export type IncomeSource = 'Forecast' | 'Realized' | 'Dismissed' | 'NotConfigured' | 'None'
export interface IntegratedIncome { source: IncomeSource; workedCompetence: string | null; businessDays: number | null; billableDays: number | null; hoursPerDay: string | null; hourlyRate: string | null; expectedGross: string | null; paymentDate: string | null; realizedIncome: string; adjusted: boolean; inferred?: boolean }
export interface IntegratedPj { opening: string | null; pendingIncome: string; pendingExpense: string; taxReserve: string; taxReserveProjected?: boolean; taxObligationRegistered: boolean; /** Tributos pagos ou cadastrados no mês: saem da reserva. */ taxPaid?: string | null; taxRemaining?: string | null; operationalReserve: string; closing: string | null; available: string | null; suggestedTransfer: string | null }
export interface IntegratedPf { opening: string | null; closing: string | null; entries: string; exits: string; result: string; fixedPending: string; cardsOutstanding: string; otherPending: string; transfersIn: string }
export interface IntegratedOverdraft { limit: string | null; usedStart: string; usedEnd: string; available: string | null; excess: string; recovery: string; target: string | null; targetState: 'Fixed' | 'Provisional' | 'None'; achievementPercent: string | null }
export interface IntegratedMonthlyCash {
  pjIncome: string
  pjExpenses: string
  pfIncome: string
  pfTransfersIn: string
  pfTransfersOut: string
  pfEntries: string
  pfExpenses: string
  pfResult: string
  expenseDetails?: { realized: string; ordinaryPending: string; debtPending: string; cardPending: string; bankPendingUncovered: string; bankPendingAmbiguous: string; otherPending: string;
    bankDebits?: { id: string; date: string; amount: string; description: string; state: 'Covered' | 'Uncovered' | 'Ambiguous'; coveredBy: string | null; candidateCount: number }[] } | null
}

export interface IntegratedAutoTransfer {
  date: string
  amount: string
  windowEnd: string | null
  minimumBalanceDate: string | null
  minimumBalance: string | null
  taxReserve: string | null
  operationalReserve: string | null
  /** Fórmula do repasse: recebimento PJ − imposto do mês (sobre o recebimento do mês anterior) − despesas da PJ no mês. */
  receipt?: string | null
  monthExpenses?: string | null
  /** A fórmula passaria do que a PJ pode ceder: o repasse foi limitado pelo saldo. */
  limitedByBalance?: boolean
}

export interface IntegratedMonth { competence: string; periodKind: 'Past' | 'Current' | 'Future'; income: IntegratedIncome; pj: IntegratedPj; transfers: { plannedPjToPf: string; realizedPjToPf: string; autoProjectedPjToPf?: string; dependsOnInferredIncome?: boolean; otherPfTransfersIn?: string | null; automaticTransfers?: IntegratedAutoTransfer[] | null; registeredTransfers?: { id: string; date: string; amount: string; realized: boolean }[] | null }; pf: IntegratedPf; overdraft: IntegratedOverdraft | null; cards: PlanCards; complete: boolean; quality: string[]; monthlyCash?: IntegratedMonthlyCash | null }
export interface IntegratedProjection { incomeForecastActive: boolean; pjAccountId: string | null; pjAccountName: string | null; pfAccountId: string | null; pfAccountName: string | null; recoveryOverPeriod: string | null; months: IntegratedMonth[]; incomeInferred?: boolean }
export interface SixMonthPlan {
  from: string; through: string; asOf: string; scope: PlanActualScope; months: PlanMonth[]
  summary: { highestRiskMonths: string[]; monthsWithoutPlan: number; monthsWithRisk: number; plannedResult: string | null; projectedResult: string }
  integrated?: IntegratedProjection | null
}

export type ForecastStatus = 'Forecast' | 'Realized' | 'Dismissed'
export interface IncomeForecastMonth {
  workedCompetence: string; paymentDate: string; businessDays: number; billableDays: number; grossAmount: string; taxReserve: string; status: ForecastStatus; realizedAmount: string
  daysAdjusted: boolean; amountAdjusted: boolean; dateAdjusted: boolean
}
export interface IncomeForecastSettings {
  exists: boolean; isActive: boolean; accountId: string | null; accountName: string | null; hourlyRate: string; hoursPerDay: string; paymentDay: number; paymentOffsetMonths: number
  taxReservePercent: string; operationalReserve: string; months: IncomeForecastMonth[]; accounts: { id: string; name: string; scope: string }[]
}
export interface IncomeForecastInput { accountId: string | null; hourlyRate: string; hoursPerDay: string; paymentDay: number; paymentOffsetMonths: number; taxReservePercent: string; operationalReserve: string; isActive: boolean }
export interface IncomeForecastMonthInput { billableDays?: number | null; expectedAmount?: string | null; paymentDate?: string | null; isDismissed: boolean }

/** Corpo de uma linha. Na receita por hora, informe valor/hora, horas por dia e dias faturáveis (o valor é calculado pelo backend) e omita `amount`. */
export interface PlanLineInput {
  competence?: string; kind: PlanLineKind; nature: PlanLineNature | null; description: string; accountId: string | null; destinationAccountId?: string | null
  categoryId: string | null; amount?: string | null; expectedDate: string | null; hourlyRate?: string | null; hoursPerDay?: string | null; billableDays?: number | null; note?: string | null
}

const base = (workspaceId: string) => `/api/financial-workspaces/${encodeURIComponent(workspaceId)}/monthly-plan`
const read = { headers: { Accept: 'application/json' } }
async function write<T>(method: 'POST' | 'PUT' | 'DELETE', url: string, body: unknown, fallback: string): Promise<T> {
  return requestJson<T>(url, {
    method, headers: { Accept: 'application/json', ...(body === undefined ? {} : { 'Content-Type': 'application/json' }), [CSRF_HEADER]: await getCsrfToken() },
    body: body === undefined ? undefined : JSON.stringify(body),
  }, { fallback })
}

export function getMonthlyPlan(workspaceId: string, competence: string, scope: PlanScopeChoice, signal?: AbortSignal): Promise<MonthlyPlan> {
  const query = new URLSearchParams({ competence, scope: scope.kind })
  if (scope.kind === 'account' && scope.accountId) query.set('accountId', scope.accountId)
  return requestJson<MonthlyPlan>(`${base(workspaceId)}?${query}`, { ...read, signal }, { fallback: 'Falha ao carregar o planejamento mensal.' }).then(data => {
    if (!data?.scope || !data.planned || !Array.isArray(data.lines) || !data.execution) throw new Error('Resposta inesperada do planejamento mensal.')
    return data
  })
}

/** Saída do cheque especial num cenário. `exitMonth` nulo = sem saída no horizonte. Dinheiro como texto decimal exato, sem sinal. */
export interface OverdraftScenario { exitMonth: string | null; deepestMonth: string; deepestUsed: string }
/**
 * FINUX-43: `known` só com o já conhecido (nulo = a conta não usa o limite no horizonte ou falta saldo); `targets` gastando até as metas. `targetsState`: Applied, NotDefined (sem metas) ou
 * OtherAccount (as metas são da conta PF principal). `charges`: juros e IOF estimados até a saída de `known`, ou no horizonte.
 */
export interface OverdraftOutlook {
  accountId: string; horizonMonths: number; known: OverdraftScenario | null; targets: OverdraftScenario | null; targetsState: 'Applied' | 'NotDefined' | 'OtherAccount'
  monthsWithoutTargets: string[]; charges: string | null; chargesIncluded: boolean
}

export const getOverdraftOutlook = (workspaceId: string, accountId: string, signal?: AbortSignal): Promise<OverdraftOutlook> =>
  requestJson<OverdraftOutlook>(`${base(workspaceId)}/overdraft-outlook?${new URLSearchParams({ accountId })}`, { ...read, signal }, { fallback: 'Falha ao carregar a saída do cheque especial.' })

/** FINUX-61. `Unfeasible`: a redução passa de todo o gasto previsto de um mês. `keepAfterExit`: parar de reduzir na saída faz a conta voltar ao limite. */
export interface ExitPlanOption { exitMonth: string; cutMonths: number; monthlyReduction: string; interestSaved: string | null; fit: 'FreeSpending' | 'Commitments' | 'Unfeasible'; keepAfterExit: boolean }
export interface ExitPlanMonth { competence: string; plannedUsed: string; actualUsed: string | null; difference: string | null; state: 'Done' | 'Behind' | 'InProgress' | 'Upcoming' | 'Unavailable' }
export interface SavedExitPlan { savedOn: string; startMonth: string; exitMonth: string; monthlyReduction: string; interestSaved: string | null; basis: 'Targets' | 'Known'; months: ExitPlanMonth[] }
export interface OverdraftExitPlan {
  accountId: string; accountName: string; state: 'Ready' | 'NoUse' | 'LeavingSoon' | 'Unavailable'; basis: 'Targets' | 'Known'; startMonth: string; naturalExit: string | null
  horizonMonths: number; chargesIncluded: boolean; monthsWithoutTargets: string[]; options: ExitPlanOption[]; saved: SavedExitPlan | null
}

const exitPlanUrl = (workspaceId: string, accountId?: string) => `${base(workspaceId)}/overdraft-exit-plan${accountId ? `?${new URLSearchParams({ accountId })}` : ''}`
/** Sem conta: a PF principal. */
export const getOverdraftExitPlan = (workspaceId: string, accountId: string | undefined, signal?: AbortSignal): Promise<OverdraftExitPlan> =>
  requestJson<OverdraftExitPlan>(exitPlanUrl(workspaceId, accountId), { ...read, signal }, { fallback: 'Falha ao carregar o plano de saída do cheque especial.' }).then(data => {
    if (!Array.isArray(data?.options)) throw new Error('Resposta inesperada do plano de saída do cheque especial.')
    return data
  })
/** O servidor recalcula e recusa se o valor mostrado já não for o da projeção. */
export const saveOverdraftExitPlan = (workspaceId: string, accountId: string, { exitMonth, monthlyReduction }: ExitPlanOption) =>
  write<OverdraftExitPlan>('POST', exitPlanUrl(workspaceId), { accountId, exitMonth, monthlyReduction }, 'Falha ao salvar o plano de saída.')
export const endOverdraftExitPlan = (workspaceId: string, accountId: string) =>
  write<OverdraftExitPlan>('DELETE', exitPlanUrl(workspaceId, accountId), undefined, 'Falha ao encerrar o plano de saída.')

export function getSixMonthPlan(workspaceId: string, from: string, scope: PlanScopeChoice, signal?: AbortSignal, months?: number): Promise<SixMonthPlan> {
  const query = new URLSearchParams({ from, scope: scope.kind })
  if (scope.kind === 'account' && scope.accountId) query.set('accountId', scope.accountId)
  if (months) query.set('months', String(months)) // sem isso, seis
  return requestJson<SixMonthPlan>(`${base(workspaceId)}/six-months?${query}`, { ...read, signal }, { fallback: 'Falha ao carregar o planejamento de seis meses.' }).then(data => {
    if (!data?.scope || !Array.isArray(data.months) || !data.summary) throw new Error('Resposta inesperada do planejamento de seis meses.')
    return data
  })
}

export type SimulationKind = 'purchase' | 'saving' | 'debt'
export interface SimulationInput { kind: SimulationKind; amount: string; months: number; currentInstallment?: string; currentMonths?: number; upfront?: string }
export interface FinancialSimulation {
  kind: SimulationKind; from: string; asOf: string; scopeKind: string; accountName: string | null; newTotal: string | null; currentTotal: string | null; termMonths: number; displayedMonths: number
  months: { competence: string; cashDelta: string; budgetDelta: string | null; baseConsumption: string | null; simulatedConsumption: string | null; budgetTarget: string | null; baseClosing: string | null; simulatedClosing: string | null; baseOverdraftUsed: string | null; simulatedOverdraftUsed: string | null; complete: boolean }[]
}

export function simulateFinancialPlan(workspaceId: string, from: string, scope: PlanScopeChoice, input: SimulationInput) {
  const query = new URLSearchParams({ from, scope: scope.kind })
  if (scope.kind === 'account' && scope.accountId) query.set('accountId', scope.accountId)
  return write<FinancialSimulation>('POST', `${base(workspaceId)}/simulation?${query}`, input, 'Falha ao simular o planejamento.')
}

export const createPlanLine = (workspaceId: string, input: PlanLineInput) => write<PlanLine>('POST', `${base(workspaceId)}/lines`, input, 'Falha ao salvar a linha do planejamento.')
export const revisePlanLine = (workspaceId: string, id: string, input: PlanLineInput) => write<PlanLine>('PUT', `${base(workspaceId)}/lines/${encodeURIComponent(id)}`, input, 'Falha ao revisar a linha do planejamento.')
export const removePlanLine = (workspaceId: string, id: string, note?: string) =>
  write<PlanLine>('DELETE', `${base(workspaceId)}/lines/${encodeURIComponent(id)}${note ? `?note=${encodeURIComponent(note)}` : ''}`, undefined, 'Falha ao remover a linha do planejamento.')
export const copyMonthlyPlan = (workspaceId: string, fromCompetence: string, toCompetence: string) =>
  write<CopyResult>('POST', `${base(workspaceId)}/copy`, { fromCompetence, toCompetence, confirm: true }, 'Falha ao copiar o planejamento.')

export function getPlanHistory(workspaceId: string, competence: string, subjectId?: string, signal?: AbortSignal): Promise<PlanHistoryEntry[]> {
  const query = new URLSearchParams({ competence })
  if (subjectId) query.set('subjectId', subjectId)
  return requestJson<PlanHistoryEntry[]>(`${base(workspaceId)}/history?${query}`, { ...read, signal }, { fallback: 'Falha ao carregar o histórico do planejamento.' })
}

export const getWorkingDays = (workspaceId: string, competence: string, signal?: AbortSignal) =>
  requestJson<WorkingDays>(`${base(workspaceId)}/working-days?competence=${encodeURIComponent(competence)}`, { ...read, signal }, { fallback: 'Falha ao carregar o calendário de dias úteis.' })

/** Valor esperado de uma receita por hora, calculado pelo backend (nada é gravado). */
export function previewHourlyIncome(workspaceId: string, competence: string, hourlyRate: string, hoursPerDay: string, billableDays: number, signal?: AbortSignal) {
  const query = new URLSearchParams({ competence, hourlyRate, hoursPerDay, billableDays: String(billableDays) })
  return requestJson<HourlyIncomePreview>(`${base(workspaceId)}/hourly-income?${query}`, { ...read, signal }, { fallback: 'Falha ao calcular a receita por hora.' })
}

export const addNonWorkingDay = (workspaceId: string, date: string, kind: NonWorkingDay['kind'], description: string) =>
  write<NonWorkingDay>('POST', `${base(workspaceId)}/non-working-days`, { date, kind, description }, 'Falha ao cadastrar o dia.')
export const removeNonWorkingDay = (workspaceId: string, id: string, competence: string) =>
  write<WorkingDays>('DELETE', `${base(workspaceId)}/non-working-days/${encodeURIComponent(id)}?competence=${encodeURIComponent(competence)}`, undefined, 'Falha ao remover o dia.')

export const getIncomeForecast = (workspaceId: string, from: string, signal?: AbortSignal) =>
  requestJson<IncomeForecastSettings>(`${base(workspaceId)}/income-forecast?from=${encodeURIComponent(from)}`, { ...read, signal }, { fallback: 'Falha ao carregar a previsão de receita.' })
export const saveIncomeForecast = (workspaceId: string, input: IncomeForecastInput) =>
  write<IncomeForecastSettings>('PUT', `${base(workspaceId)}/income-forecast`, input, 'Falha ao salvar a previsão de receita.')
export const saveForecastMonth = (workspaceId: string, workedCompetence: string, input: IncomeForecastMonthInput) =>
  write<IncomeForecastSettings>('PUT', `${base(workspaceId)}/income-forecast/months/${encodeURIComponent(workedCompetence)}`, input, 'Falha ao ajustar a competência.')
export const removeForecastMonth = (workspaceId: string, workedCompetence: string) =>
  write<IncomeForecastSettings>('DELETE', `${base(workspaceId)}/income-forecast/months/${encodeURIComponent(workedCompetence)}`, undefined, 'Falha ao restaurar o cálculo da competência.')
