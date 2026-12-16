import { useSyncExternalStore } from 'react'

/**
 * "Ocultar valores": preferência deste aparelho (localStorage), lida antes da primeira renderização para o valor nunca piscar na tela.
 * Quem formata dinheiro consulta `valuesHidden()`; a raiz da área logada usa `useValuesHidden()` para redesenhar tudo quando a preferência muda.
 * É privacidade de tela (alguém olhando por perto), não controle de acesso: os dados continuam no navegador.
 */
const KEY = 'saldo360.hide-values'

const read = () => { try { return window.localStorage.getItem(KEY) === '1' } catch { return false } }

let hidden = typeof window !== 'undefined' && read()
const listeners = new Set<() => void>()

const update = (value: boolean) => {
  if (value === hidden) return
  hidden = value
  listeners.forEach(listener => listener())
}

export const valuesHidden = () => hidden

export function setValuesHidden(value: boolean) {
  try { if (value) window.localStorage.setItem(KEY, '1'); else window.localStorage.removeItem(KEY) } catch { /* sem armazenamento: vale só até recarregar */ }
  update(value)
}

const subscribe = (listener: () => void) => {
  // Outra aba do mesmo aparelho mudou a preferência (chave nula = armazenamento limpo).
  const onStorage = (event: StorageEvent) => { if (event.key === KEY || event.key === null) update(read()) }
  listeners.add(listener)
  window.addEventListener('storage', onStorage)
  return () => { listeners.delete(listener); window.removeEventListener('storage', onStorage) }
}

export const useValuesHidden = () => useSyncExternalStore(subscribe, valuesHidden)
