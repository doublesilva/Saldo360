import { getCsrfToken, CSRF_HEADER } from './csrf'

export interface PersonalWorkspace { id: string; ownerUserId: string; name: string; type: 'Personal'; isActive: boolean }

const PERSONAL_URL = '/api/me/financial-workspace'

/** Só lê (o index.html adianta este pedido). null quando não deu para ler: primeiro acesso (204), API anterior a esta leitura ou falha — quem decide é o POST. */
async function findPersonal(signal?: AbortSignal): Promise<Response | null> {
  try {
    const response = await fetch(PERSONAL_URL, { signal, headers: { Accept: 'application/json' } })
    return response.status === 200 || response.status === 409 ? response : null
  } catch (error: unknown) {
    if (signal?.aborted) throw error
    return null
  }
}

export async function ensurePersonal(signal?: AbortSignal): Promise<PersonalWorkspace> {
  const response = await findPersonal(signal) ?? await fetch(PERSONAL_URL, { method: 'POST', signal, headers: { [CSRF_HEADER]: await getCsrfToken(), Accept: 'application/json' } })
  if (!response.ok) throw new Error(`Não foi possível abrir seu orçamento (HTTP ${response.status}).`)
  const result = await response.json() as PersonalWorkspace
  if (result.type !== 'Personal' || !result.isActive) throw new Error('Orçamento pessoal indisponível.')
  return result
}
