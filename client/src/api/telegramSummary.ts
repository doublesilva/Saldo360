import { requestJson } from './apiErrors'
import { CSRF_HEADER, getCsrfToken } from './csrf'

export type TelegramFrequency = 'Daily' | 'Weekly' | 'Monthly'
export interface TelegramSchedule { frequency: TelegramFrequency; weekday: number | null; dayOfMonth: number | null; time: string }
export type TelegramStatus = 'AwaitingChat' | 'AwaitingApproval' | 'Expired' | 'Active' | 'Revoked'
/** Na ordem da mensagem. */
export const telegramIndicators = ['FinancialHealth', 'Budget', 'MonthClosing', 'OverdraftExit', 'Attention'] as const
export type TelegramIndicator = typeof telegramIndicators[number]
export interface TelegramValuesPreview { text: string; accountId: string; version: number; omitted: TelegramIndicator[]; buttons: string[] }
export interface TelegramSummary {
  available: boolean
  status: TelegramStatus | null
  schedule: TelegramSchedule | null
  expiresAt: string | null
  consentedAt: string | null
  nextRunAt: string | null
  revokedReason: 'User' | 'Chat' | 'ChatBlocked' | 'TooManyAttempts' | 'BotChanged' | null
  lastDelivery: { dueAt: string; status: 'Pending' | 'Sending' | 'Sent' | 'Failed' | 'Uncertain' | 'Cancelled'; diagnostic: string | null; withValues: boolean } | null
  contentVersion: number
  preview: string
  /** Valores autorizados; `paused` = as mensagens saem sem eles até novo consentimento. */
  values: { indicators: TelegramIndicator[]; consentedAt: string; paused: boolean } | null
}
export interface TelegramLink { url: string; expiresAt: string }

const path = (workspaceId: string, suffix = '') => `/api/financial-workspaces/${encodeURIComponent(workspaceId)}/telegram-summary${suffix}`

async function send<T>(method: string, url: string, fallback: string, body?: unknown): Promise<T> {
  return requestJson<T>(url, {
    method, cache: 'no-store',
    headers: { Accept: 'application/json', [CSRF_HEADER]: await getCsrfToken(), ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  }, { fallback, resultUncertainOnTimeout: true })
}

export const getTelegramSummary = (workspaceId: string, signal?: AbortSignal) =>
  requestJson<TelegramSummary>(path(workspaceId), { signal, cache: 'no-store', headers: { Accept: 'application/json' } }, { fallback: 'Falha ao carregar o aviso pelo Telegram.' })
export const startTelegramLink = (workspaceId: string, schedule: TelegramSchedule) => send<TelegramLink>('POST', path(workspaceId, '/link'), 'Falha ao criar o link do Telegram.', schedule)
export const approveTelegram = (workspaceId: string, code: string, consentVersion: number) =>
  send<TelegramSummary>('POST', path(workspaceId, '/approve'), 'Falha ao ativar o aviso.', { code, consentVersion })
export const rescheduleTelegram = (workspaceId: string, schedule: TelegramSchedule) => send<TelegramSummary>('PUT', path(workspaceId, '/schedule'), 'Falha ao mudar o horário.', schedule)
export const sendTelegramNow = (workspaceId: string) => send<TelegramSummary>('POST', path(workspaceId, '/send'), 'Falha ao enviar agora.')
export const previewTelegramValues = (workspaceId: string, indicators: TelegramIndicator[]) =>
  requestJson<TelegramValuesPreview>(path(workspaceId, `/values/preview?${indicators.map(indicator => `indicators=${indicator}`).join('&')}`),
    { cache: 'no-store', headers: { Accept: 'application/json' } }, { fallback: 'Falha ao montar a prévia.' })
export const allowTelegramValues = (workspaceId: string, indicators: TelegramIndicator[], preview: TelegramValuesPreview) =>
  send<TelegramSummary>('PUT', path(workspaceId, '/values'), 'Falha ao autorizar os valores.', { indicators, accountId: preview.accountId, consentVersion: preview.version })
export const removeTelegramValues = (workspaceId: string) => send<TelegramSummary>('DELETE', path(workspaceId, '/values'), 'Falha ao parar de enviar valores.')
export const revokeTelegram = (workspaceId: string) => send<TelegramSummary>('DELETE', path(workspaceId), 'Falha ao cancelar o aviso.')
