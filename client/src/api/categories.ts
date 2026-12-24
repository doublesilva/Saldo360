import { CSRF_HEADER, getCsrfToken } from './csrf'

export type CategoryType = 'Income' | 'Expense'

export const CATEGORY_NAME_MAX_LENGTH = 100

/**
 * Categoria de receita ou despesa da família. O tipo não muda depois de criada. Há no máximo dois níveis: a principal e a subcategoria
 * (`parentCategoryId` preenchido, mesmo tipo da principal). `isAvailable` diz se pode receber NOVAS classificações (ativa e, numa
 * subcategoria, com a principal também ativa); registros já classificados continuam legíveis de qualquer forma.
 */
export interface FinancialCategory {
  id: string
  name: string
  type: CategoryType
  isActive: boolean
  createdAt: string
  parentCategoryId?: string | null
  parentName?: string | null
  isAvailable?: boolean
  /**
   * Entrada que não é receita (resgate, crédito do cartão para Pix, empréstimo recebido): o lançamento continua no saldo, mas fica fora de "Receitas".
   * Marcada numa categoria principal de receita; numa subcategoria vem o efeito herdado da principal.
   */
  excludedFromRevenue?: boolean
  /** Despesa essencial, usada só na cobertura da reserva. Marcada na principal ou numa subcategoria; a marca da principal vale para as subcategorias. */
  isEssential?: boolean
  /** Receita que entra sem o trabalho da pessoa, usada só em Liberdade financeira. A marca da principal vale para as subcategorias. */
  isIndependentIncome?: boolean
  /** "Categoria / Subcategoria", ou só o nome numa categoria principal. */
  path?: string
  /** Foi juntada a outra categoria: fica inativa e só volta a ser usada se a fusão for desfeita. */
  mergedIntoCategoryId?: string | null
}

/** Quantos registros de uma origem (ex.: "Lançamentos") usam a categoria ou alguma das suas subcategorias. */
export interface CategoryReference {
  source: string
  label: string
  count: number
}

/** Configuração ainda ativa que depende da categoria (hoje, recorrências ativas ou pausadas). */
export interface CategoryDependency {
  kind: string
  id: string
  description: string
}

/** Efeito de excluir ou inativar. Numa principal, os números incluem as suas subcategorias. */
export interface CategoryImpact {
  categoryId: string
  name: string
  isSubcategory: boolean
  subcategoryCount: number
  references: CategoryReference[]
  activeDependencies: CategoryDependency[]
  totalReferences: number
  canDelete: boolean
  canDeactivate: boolean
}

/** Erros por campo (400), nome duplicado (409, em `name`) ou inativação impedida por configurações ativas (409, com `blocked`). */
export type SaveCategoryResult =
  | { ok: true; category: FinancialCategory }
  | { ok: false; errors: Record<string, string[]>; blocked?: CategoryImpact }

const jsonHeaders = { Accept: 'application/json' }

function categoriesUrl(workspaceId: string, categoryId?: string): string {
  const base = `/api/financial-workspaces/${encodeURIComponent(workspaceId)}/categories`
  return categoryId ? `${base}/${encodeURIComponent(categoryId)}` : base
}

export async function listCategories(
  workspaceId: string,
  includeInactive: boolean,
  signal?: AbortSignal,
): Promise<FinancialCategory[]> {
  const url = includeInactive ? `${categoriesUrl(workspaceId)}?includeInactive=true` : categoriesUrl(workspaceId)
  const response = await fetch(url, { signal, headers: jsonHeaders })
  if (!response.ok) throw new Error(`Falha ao carregar as categorias (HTTP ${response.status}).`)
  return (await response.json()) as FinancialCategory[]
}

async function send(method: 'POST' | 'PUT', url: string, body: unknown, expected: number): Promise<SaveCategoryResult> {
  const response = await fetch(url, {
    method,
    headers: { ...jsonHeaders, 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() },
    body: JSON.stringify(body),
  })

  if (response.status === expected) return { ok: true, category: (await response.json()) as FinancialCategory }
  if (response.status === 400) {
    const problem = (await response.json().catch(() => ({}))) as { errors?: Record<string, string[]> }
    if (problem.errors) return { ok: false, errors: problem.errors }
  }
  if (response.status === 409) {
    const problem = (await response.json().catch(() => ({}))) as { title?: string; code?: string; impact?: CategoryImpact }
    if (problem.code === 'CATEGORY_HAS_ACTIVE_DEPENDENCIES' && problem.impact) {
      return { ok: false, errors: { isActive: [problem.title ?? 'Há configurações ativas que usam esta categoria.'] }, blocked: problem.impact }
    }
    return { ok: false, errors: { name: [problem.title ?? 'Já existe uma categoria com esse nome neste nível.'] } }
  }
  if (response.status === 404) throw new Error('Categoria ou orçamento não encontrado.')
  throw new Error(`Falha ao salvar a categoria (HTTP ${response.status}).`)
}

/** Cria uma categoria principal ou, com `parentCategoryId`, uma subcategoria (o tipo é o da principal e não é enviado). */
export function createCategory(
  workspaceId: string,
  name: string,
  type: CategoryType,
  parentCategoryId?: string,
): Promise<SaveCategoryResult> {
  return send('POST', categoriesUrl(workspaceId), parentCategoryId ? { name, parentCategoryId } : { name, type }, 201)
}

/** Renomeia e/ou ativa/desativa. O tipo não é enviado: é imutável. */
export function updateCategory(
  workspaceId: string,
  categoryId: string,
  name: string,
  isActive: boolean,
): Promise<SaveCategoryResult> {
  return send('PUT', categoriesUrl(workspaceId, categoryId), { name, isActive }, 200)
}

/** Marca (ou desmarca) uma categoria principal de receita como "não é receita". Nome e situação vão como estão: só a opção muda. */
export function setCategoryExcludedFromRevenue(
  workspaceId: string,
  category: FinancialCategory,
  excludedFromRevenue: boolean,
): Promise<SaveCategoryResult> {
  return send('PUT', categoriesUrl(workspaceId, category.id), { name: category.name, isActive: category.isActive, excludedFromRevenue }, 200)
}

/** Marca (ou desmarca) uma categoria de despesa como essencial. Não altera saldo, orçamento nem lançamentos. */
export function setCategoryEssential(workspaceId: string, category: Pick<FinancialCategory, 'id' | 'name' | 'isActive'>, isEssential: boolean): Promise<SaveCategoryResult> {
  return send('PUT', categoriesUrl(workspaceId, category.id), { name: category.name, isActive: category.isActive, isEssential }, 200)
}

/** Marca (ou desmarca) uma categoria de receita como renda que não depende do trabalho. Não altera saldo, orçamento nem lançamentos. */
export function setCategoryIndependentIncome(workspaceId: string, category: Pick<FinancialCategory, 'id' | 'name' | 'isActive'>, isIndependentIncome: boolean): Promise<SaveCategoryResult> {
  return send('PUT', categoriesUrl(workspaceId, category.id), { name: category.name, isActive: category.isActive, isIndependentIncome }, 200)
}

export interface EssentialSuggestion {
  categoryId: string
  name: string
  parentName: string | null
  monthsWithExpenses: number
  monthsAnalyzed: number
  includesSubcategories: boolean
}

/** Categorias que costumam ser essenciais e têm gasto regular. Não marca nada. */
export async function listEssentialSuggestions(workspaceId: string): Promise<EssentialSuggestion[]> {
  const response = await fetch(`${categoriesUrl(workspaceId)}/essential-suggestions`, { headers: jsonHeaders })
  if (!response.ok) throw new Error(`Falha ao carregar as sugestões (HTTP ${response.status}).`)
  return (await response.json()) as EssentialSuggestion[]
}

/** Efeito de excluir ou inativar a categoria (registros vinculados e configurações ativas dependentes). */
export async function getCategoryImpact(workspaceId: string, categoryId: string): Promise<CategoryImpact> {
  const response = await fetch(`${categoriesUrl(workspaceId, categoryId)}/impact`, { headers: jsonHeaders })
  if (!response.ok) throw new Error(`Falha ao verificar o uso da categoria (HTTP ${response.status}).`)
  return (await response.json()) as CategoryImpact
}

/**
 * Exclusão: só ocorre sem vínculos. `in-use` traz o impacto (a alternativa é inativar); `confirmation-required` indica uma principal com
 * subcategorias sem `confirmSubcategories`.
 */
export type DeleteCategoryResult =
  | { kind: 'deleted' }
  | { kind: 'in-use'; impact: CategoryImpact }
  | { kind: 'confirmation-required'; impact: CategoryImpact }

export async function deleteCategory(
  workspaceId: string,
  categoryId: string,
  confirmSubcategories = false,
): Promise<DeleteCategoryResult> {
  const url = `${categoriesUrl(workspaceId, categoryId)}${confirmSubcategories ? '?confirmSubcategories=true' : ''}`
  const response = await fetch(url, { method: 'DELETE', headers: { ...jsonHeaders, [CSRF_HEADER]: await getCsrfToken() } })
  if (response.status === 204) return { kind: 'deleted' }
  if (response.status === 409) {
    const problem = (await response.json().catch(() => ({}))) as { code?: string; impact?: CategoryImpact }
    if (problem.impact) {
      return { kind: problem.code === 'CATEGORY_DELETE_CONFIRMATION_REQUIRED' ? 'confirmation-required' : 'in-use', impact: problem.impact }
    }
  }
  if (response.status === 404) throw new Error('Categoria ou orçamento não encontrado.')
  throw new Error(`Falha ao excluir a categoria (HTTP ${response.status}).`)
}

export type MergeGoals = 'Source' | 'Target'

export interface CategoryMergeSide {
  id: string
  label: string
  isEssential: boolean
  isIndependentIncome: boolean
}

/** O que juntar `source` em `target` mudaria. `blocker` = por que não é possível. */
export interface CategoryMergePreview {
  source: CategoryMergeSide
  target: CategoryMergeSide
  changes: CategoryReference[]
  totalRecords: number
  officialInvoiceRecords: number
  goalsChoiceRequired: boolean
  canKeepSourceGoals: boolean
  blocker: string | null
}

export interface CategoryMerge {
  id: string
  sourceCategoryId: string
  source: string
  targetCategoryId: string
  target: string
  recordCount: number
  createdAt: string
  undoBlocker: string | null
}

async function mergeRequest<T>(url: string, what: string, init?: { body?: unknown; signal?: AbortSignal; post?: boolean }): Promise<T> {
  const response = await fetch(url, init?.post
    ? { method: 'POST', headers: { ...jsonHeaders, 'Content-Type': 'application/json', [CSRF_HEADER]: await getCsrfToken() }, body: init.body === undefined ? undefined : JSON.stringify(init.body) }
    : { signal: init?.signal, headers: jsonHeaders })
  if (response.ok) return (await response.json()) as T
  if (response.status === 404) throw new Error('Categoria, fusão ou orçamento não encontrado.')
  const problem = (await response.json().catch(() => ({}))) as { title?: string }
  throw new Error((response.status === 400 || response.status === 409) && problem.title ? problem.title : `Falha ao ${what} (HTTP ${response.status}).`)
}

/** Prévia da fusão: não altera nada. */
export const previewCategoryMerge = (workspaceId: string, sourceId: string, targetId: string, signal?: AbortSignal) =>
  mergeRequest<CategoryMergePreview>(`${categoriesUrl(workspaceId, sourceId)}/merge-preview?targetId=${encodeURIComponent(targetId)}`, 'carregar a prévia', { signal })

/** Junta as categorias da prévia. `expectedRecords` é o total mostrado: se mudou, o servidor recusa e nada é alterado. */
export const mergeCategory = (workspaceId: string, sourceId: string, targetCategoryId: string, expectedRecords: number, keepGoals: MergeGoals | null) =>
  mergeRequest<CategoryMerge>(`${categoriesUrl(workspaceId, sourceId)}/merge`, 'juntar as categorias', { post: true, body: { targetCategoryId, keepGoals, expectedRecords } })

export const listCategoryMerges = (workspaceId: string) => mergeRequest<CategoryMerge[]>(`${categoriesUrl(workspaceId)}/merges`, 'carregar as fusões')

/** `kept` = registros que não voltaram porque foram reclassificados ou excluídos depois da fusão. */
export const undoCategoryMerge = (workspaceId: string, mergeId: string) =>
  mergeRequest<{ restored: number; kept: number }>(`${categoriesUrl(workspaceId)}/merges/${encodeURIComponent(mergeId)}/undo`, 'desfazer a fusão', { post: true })

/** O que acontece com um item do catálogo: criado, já existente (reutilizado) ou mantido inativo/ignorado. */
export type DefaultCategoryAction = 'Create' | 'Exists' | 'ExistsInactive' | 'SkippedParentInactive'

export interface DefaultSubcategoryPlan {
  name: string
  action: DefaultCategoryAction
  existingId?: string | null
}

export interface DefaultCategoryPlan {
  name: string
  type: CategoryType
  action: DefaultCategoryAction
  existingId?: string | null
  subcategories: DefaultSubcategoryPlan[]
}

export interface DefaultCategoriesPreview {
  catalogVersion: number
  categoriesToCreate: number
  subcategoriesToCreate: number
  categories: DefaultCategoryPlan[]
}

export interface DefaultCategoriesApplied {
  categoriesCreated: number
  subcategoriesCreated: number
  applied: DefaultCategoriesPreview
}

/** Pré-visualização de "Adicionar categorias padrão": não altera nada. */
export async function previewDefaultCategories(workspaceId: string, signal?: AbortSignal): Promise<DefaultCategoriesPreview> {
  const response = await fetch(`${categoriesUrl(workspaceId)}/defaults`, { signal, headers: jsonHeaders })
  if (!response.ok) throw new Error(`Falha ao carregar as categorias padrão (HTTP ${response.status}).`)
  return (await response.json()) as DefaultCategoriesPreview
}

/** Acrescenta o que falta do catálogo; repetir não cria duplicatas e nada existente é alterado. */
export async function applyDefaultCategories(workspaceId: string): Promise<DefaultCategoriesApplied> {
  const response = await fetch(`${categoriesUrl(workspaceId)}/defaults`, {
    method: 'POST',
    headers: { ...jsonHeaders, [CSRF_HEADER]: await getCsrfToken() },
  })
  if (!response.ok) throw new Error(`Falha ao adicionar as categorias padrão (HTTP ${response.status}).`)
  return (await response.json()) as DefaultCategoriesApplied
}
