import { createElement, lazy, useState, type ComponentType } from 'react'

const RELOADED_AT = 'saldo360.tela-recarregada-em'
const RELOAD_WINDOW_MS = 60_000

/** Recarrega no máximo uma vez por minuto: se a versão nova também falhar, quem decide é a pessoa, e a página não entra em ciclo. */
function firstReload(): boolean {
  try {
    const last = Number(window.sessionStorage.getItem(RELOADED_AT))
    if (Date.now() - last < RELOAD_WINDOW_MS) return false
    window.sessionStorage.setItem(RELOADED_AT, String(Date.now()))
    return true
  } catch { return false } // sem armazenamento não há como saber se já recarregou
}

const serverAnswers = () => fetch('/index.html', { method: 'HEAD', cache: 'no-store' }).then(response => response.ok, () => false)

/**
 * Baixa o arquivo de uma tela. Depois de um deploy, a aba que já estava aberta aponta para arquivos que não existem mais: se o servidor responde, a página recarrega uma vez
 * (a URL guarda a tela e os filtros) e a promessa fica pendente até lá. Sem conexão ou na segunda falha, o erro segue para a tela mostrar.
 */
export async function loadOrReload<T>(load: () => Promise<T>, reload = () => window.location.reload()): Promise<T> {
  try { return await load() }
  catch (cause) {
    if (!await serverAnswers() || !firstReload()) throw cause
    reload()
    return new Promise<T>(() => {})
  }
}

export interface Screen<P> { View: ComponentType<P>; preload: () => Promise<void> }

/** Tela em arquivo próprio, baixada ao abrir ou por `preload`. Já baixada, aparece na hora, sem passar pelo aviso de carregamento. */
export function screen<P extends object>(load: () => Promise<ComponentType<P>>): Screen<P> {
  let loaded: ComponentType<P> | null = null
  const fetchScreen = async () => (loaded = await load())
  const create = () => lazy(async () => ({ default: await loadOrReload(fetchScreen) }))
  const Pending = create()
  function View(props: P) {
    // Escolhida ao montar: trocar de componente depois que o arquivo chega remontaria a tela e perderia o que foi digitado.
    const [Component] = useState<ComponentType<P>>(() => loaded ?? Pending)
    return createElement(Component, props)
  }
  return { View, preload: async () => { if (!loaded) await fetchScreen() } }
}

/** Baixa as telas em sequência, sem disputar a rede com a tela aberta. Uma falha aqui não aparece nem recarrega a página: a tela tenta de novo quando for aberta. */
export async function preloadAll(screens: readonly Pick<Screen<never>, 'preload'>[]): Promise<void> {
  for (const item of screens) {
    try { await item.preload() } catch { return }
  }
}
