import { requestJson } from './apiErrors'
import { CSRF_HEADER, getCsrfToken } from './csrf'

/** FINUX-66: patrimônio líquido. Todos os totais vêm somados do servidor. */
export type NetWorthState = 'Complete' | 'Partial' | 'Unavailable'
export type AssetType = 'RealEstate' | 'Vehicle' | 'Investment' | 'Other'
export type NetWorthKind = 'Account' | 'Overdraft' | 'Card' | 'Debt' | 'Tax' | AssetType
export type NetWorthOrigin = 'Entries' | 'Invoices' | 'Informed' | 'Reserve'
export type NetWorthReason = 'AccountWithoutBalance' | 'AssetWithoutValuation' | 'DebtWithoutBalance' | 'FinancingWithoutDebt' | 'AssetWithoutDebt' | 'CardIncomplete'

export interface NetWorthLine { kind: NetWorthKind; name: string; amount: string; referenceDate: string | null; origin: NetWorthOrigin; scope: string | null; isOld: boolean; assetId: string | null }
export interface NetWorthGap { reason: NetWorthReason; name: string | null }
export interface NetWorthMonth {
  competence: string; referenceDate: string; isCurrent: boolean; state: NetWorthState; assets: string; liabilities: string; net: string
  assetLines: NetWorthLine[]; liabilityLines: NetWorthLine[]; gaps: NetWorthGap[]
}
export interface AssetValuation { id: string; referenceDate: string; amount: string }
export interface Asset { id: string; name: string; type: AssetType; isPaidOff: boolean; valuations: AssetValuation[] }
/** `current` é calculado na leitura e nulo sem base; `history` são os meses encerrados, do mais novo ao mais antigo. */
export interface NetWorth { asOf: string; state: NetWorthState; current: NetWorthMonth | null; history: NetWorthMonth[]; assets: Asset[] }
export interface NetWorthSummary { asOf: string; state: NetWorthState; net: string | null }
/** Liberdade financeira: sem base, o valor é nulo e o motivo vem em `reasons`. `coveragePercent` e `months` têm uma casa, arredondados para baixo. */
export type IndependenceState = NetWorthState
export interface Independence {
  asOf: string; from: string; through: string; essentialAverage: string | null
  income: { state: IndependenceState; monthlyAverage: string | null; coveragePercent: string | null; monthlyGap: string | null; months: { competence: string; total: string }[]; sources: { name: string; total: string }[]; reasons: string[] }
  runway: { state: IndependenceState; available: string | null; months: string | null; reasons: string[] }
}
export interface AssetInput { name: string; type: AssetType; isPaidOff: boolean }
export interface ValuationInput { amount: string; referenceDate: string }

const root = (workspaceId: string) => `/api/financial-workspaces/${encodeURIComponent(workspaceId)}/net-worth`
const asset = (workspaceId: string, id: string) => `${root(workspaceId)}/assets/${encodeURIComponent(id)}`
const headers = { Accept: 'application/json' }
const write = async (url: string, method: 'POST' | 'PUT' | 'DELETE', body?: unknown) => requestJson<{ id: string }>(url,
  { method, headers: { ...headers, 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() }, body: body === undefined ? undefined : JSON.stringify(body) },
  { resultUncertainOnTimeout: true, fallback: 'Falha ao salvar o patrimônio.' })

export const getNetWorth = (workspaceId: string, signal?: AbortSignal) => requestJson<NetWorth>(root(workspaceId), { signal, headers }, { fallback: 'Falha ao carregar o patrimônio.' })
export const getNetWorthSummary = (workspaceId: string, signal?: AbortSignal) => requestJson<NetWorthSummary>(`${root(workspaceId)}/summary`, { signal, headers }, { fallback: 'Falha ao carregar o patrimônio.' })
export const getIndependence = (workspaceId: string, signal?: AbortSignal) => requestJson<Independence>(`${root(workspaceId)}/independence`, { signal, headers }, { fallback: 'Falha ao carregar os indicadores.' })
export const createAsset = (workspaceId: string, body: AssetInput & ValuationInput) => write(`${root(workspaceId)}/assets`, 'POST', body)
export const updateAsset = (workspaceId: string, id: string, body: AssetInput) => write(asset(workspaceId, id), 'PUT', body)
export const archiveAsset = (workspaceId: string, id: string) => write(asset(workspaceId, id), 'DELETE')
export const valueAsset = (workspaceId: string, id: string, body: ValuationInput) => write(`${asset(workspaceId, id)}/valuations`, 'POST', body)
export const removeValuation = (workspaceId: string, id: string, valuationId: string) => write(`${asset(workspaceId, id)}/valuations/${encodeURIComponent(valuationId)}`, 'DELETE')
