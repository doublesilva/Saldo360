import { useEffect, useState } from 'react'
import { listCategories, type FinancialCategory } from '../../api/categories'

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
