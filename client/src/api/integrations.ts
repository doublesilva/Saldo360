import { requestJson } from './apiErrors'
import { CSRF_HEADER, getCsrfToken } from './csrf'

export interface IntegrationField { key: string; label: string; help: string; secret: boolean }
/** `Unreadable` = há credencial guardada, mas a chave do servidor não a abre mais. */
export type IntegrationState = 'NotConfigured' | 'Configured' | 'Unreadable'
/** Nunca traz a credencial: depois de salva, ela não sai do servidor. */
export interface Integration {
  key: string; name: string; description: string; fields: IntegrationField[]
  state: IntegrationState; accountLabel: string | null; updatedAt: string | null
}
export interface IntegrationList { vaultReady: boolean; items: Integration[] }

const path = (key: string, action: string) => `/api/integrations/${encodeURIComponent(key)}/${action}`

async function send(method: string, url: string, fallback: string, body?: unknown): Promise<Integration> {
  return requestJson<Integration>(url, {
    method, cache: 'no-store',
    headers: { Accept: 'application/json', [CSRF_HEADER]: await getCsrfToken(), ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  }, { fallback, resultUncertainOnTimeout: true })
}

const read = <T>(url: string, signal?: AbortSignal) =>
  requestJson<T>(url, { signal, cache: 'no-store', headers: { Accept: 'application/json' } }, { fallback: 'Falha ao carregar as integrações.' })

/** Só decide se a aba aparece; quem protege os dados é o servidor, em cada chamada. */
export const getIntegrationsAccess = async (signal?: AbortSignal) => (await read<{ administrator: boolean }>('/api/integrations/access', signal)).administrator === true
export const listIntegrations = (signal?: AbortSignal) => read<IntegrationList>('/api/integrations', signal)
export const saveIntegration = (key: string, values: Record<string, string>) => send('PUT', path(key, 'credential'), 'Falha ao salvar a credencial.', { values })
export const testIntegration = (key: string) => send('POST', path(key, 'test'), 'Falha ao testar a credencial.')
export const removeIntegration = (key: string) => send('DELETE', path(key, 'credential'), 'Falha ao remover a credencial.')
