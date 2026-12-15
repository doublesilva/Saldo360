import { useEffect, useState } from 'react'
import { listCategories, type FinancialCategory } from '../../api/categories'
import { recategorizeTransaction } from '../../api/transactions'
import { CategoryOptions } from '../CategoryOptions'

/**
 * Classificação na própria linha dos últimos lançamentos: escolher a categoria grava só a categoria do lançamento (os dados de origem não mudam)
 * e recarrega a Visão Geral. Sem resposta positiva do servidor, nada muda na tela e o motivo aparece ao lado.
 */
export function OverviewClassify({ workspaceId, transactionId, description, type, categories, onClassified }: {
  workspaceId: string; transactionId: string; description: string; type: 'Income' | 'Expense'; categories: FinancialCategory[] | null; onClassified: () => void
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const choose = async (categoryId: string) => {
    if (!categoryId) return
    setBusy(true); setError(null)
    try {
      const result = await recategorizeTransaction(workspaceId, transactionId, categoryId)
      if (result.ok) onClassified()
      else setError(Object.values(result.errors).flat()[0] ?? 'Não foi possível classificar.')
    } catch (cause) { setError(cause instanceof Error ? cause.message : 'Não foi possível classificar.') } finally { setBusy(false) }
  }
  return <span className="ov-classify">
    <select aria-label={`Categoria de ${description}`} value="" disabled={busy || categories === null} onChange={event => void choose(event.target.value)}>
      <option value="">{categories === null ? 'Carregando categorias…' : busy ? 'Classificando…' : 'Classificar…'}</option>
      {categories && <CategoryOptions categories={categories} type={type} />}
    </select>
    {error && <small className="ov-negative" role="alert">{error}</small>}
  </span>
}

/** Categorias carregadas uma vez para a lista, só quando há algo a classificar. */
export function useClassifyCategories(workspaceId: string, needed: boolean) {
  const [categories, setCategories] = useState<FinancialCategory[] | null>(null)
  useEffect(() => {
    if (!needed) return
    const controller = new AbortController()
    listCategories(workspaceId, false, controller.signal).then(setCategories).catch(() => undefined)
    return () => controller.abort()
  }, [workspaceId, needed])
  return categories
}
