import { useState } from 'react'
import type { FinancialCategory } from '../../api/categories'
import { recategorizeTransaction } from '../../api/transactions'
import { CategorySelect } from '../CategorySelect'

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
  return <div className="ov-classify">
    <CategorySelect label={`Categoria de ${description}`} value="" disabled={busy || categories === null} onChange={categoryId => void choose(categoryId)}
      emptyLabel={categories === null ? 'Carregando categorias…' : busy ? 'Classificando…' : 'Classificar…'} categories={categories ?? []} type={type} />
    {error && <small className="ov-negative" role="alert">{error}</small>}
  </div>
}
