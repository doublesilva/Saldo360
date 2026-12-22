import { useState } from 'react'
import { listEssentialSuggestions, setCategoryEssential, type EssentialSuggestion } from '../api/categories'

type State = { kind: 'idle' } | { kind: 'loading' } | { kind: 'error'; message: string } | { kind: 'loaded'; items: EssentialSuggestion[] }

const messageOf = (error: unknown) => (error instanceof Error ? error.message : 'Erro desconhecido.')

/** Sugestões de categorias essenciais (FINUX-62): só são lidas ao abrir, e a marca só é feita pela pessoa, uma categoria por vez. */
export function EssentialSuggestions({ workspaceId, onMarked }: { workspaceId: string; onMarked: () => void }) {
  const [state, setState] = useState<State>({ kind: 'idle' })
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = async () => {
    try {
      setState({ kind: 'loaded', items: await listEssentialSuggestions(workspaceId) })
    } catch (failure: unknown) {
      setState({ kind: 'error', message: messageOf(failure) })
    }
  }

  const toggle = () => {
    setSaved(null)
    setError(null)
    if (state.kind !== 'idle') return setState({ kind: 'idle' })
    setState({ kind: 'loading' })
    void load()
  }

  const mark = async (item: EssentialSuggestion) => {
    setBusy(true)
    setSaved(null)
    setError(null)
    try {
      const result = await setCategoryEssential(workspaceId, { id: item.categoryId, name: item.name, isActive: true }, true)
      if (result.ok) {
        setSaved(`"${item.name}" marcada como essencial.`)
        onMarked()
        await load()
      } else setError(Object.values(result.errors).flat()[0] ?? 'Não foi possível salvar a categoria.')
    } catch (failure: unknown) {
      setError(messageOf(failure))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="category-defaults">
      <button type="button" aria-expanded={state.kind !== 'idle'} onClick={toggle}>
        Sugerir categorias essenciais
      </button>
      {state.kind === 'loading' && <p className="status status--pending">Procurando categorias…</p>}
      {state.kind === 'error' && <p className="field-error" role="alert">{state.message}</p>}
      {saved && <p className="status status--ok" role="status">{saved}</p>}
      {error && <p className="field-error" role="alert">{error}</p>}
      {state.kind === 'loaded' && (
        <div className="category-defaults__preview" role="region" aria-label="Categorias essenciais sugeridas">
          {state.items.length === 0 ? (
            <p>Nenhuma categoria a sugerir: falta gasto regular nos últimos meses fechados ou as mais comuns já estão marcadas. Você pode marcar qualquer despesa na lista abaixo.</p>
          ) : (
            <>
              <p>Costumam ser essenciais e têm gasto regular neste orçamento. Marque só o que você manteria num mês apertado: é a base da cobertura em Saúde financeira.</p>
              <ul className="essential-suggestions">
                {state.items.map((item) => (
                  <li key={item.categoryId}>
                    <span>
                      <strong>{item.parentName ? `${item.parentName} / ${item.name}` : item.name}</strong>{' '}
                      <span className="meta">
                        Gasto em {item.monthsWithExpenses} dos últimos {item.monthsAnalyzed} meses fechados{item.includesSubcategories && ' · inclui as subcategorias'}
                      </span>
                    </span>
                    <button type="button" disabled={busy} aria-label={`Marcar ${item.name} como essencial`} onClick={() => void mark(item)}>
                      Marcar essencial
                    </button>
                  </li>
                ))}
              </ul>
            </>
          )}
        </div>
      )}
    </div>
  )
}
