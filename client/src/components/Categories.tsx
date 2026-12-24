import { useEffect, useRef, useState, type FormEvent } from 'react'
import {
  CATEGORY_NAME_MAX_LENGTH,
  createCategory,
  deleteCategory,
  getCategoryImpact,
  listCategories,
  updateCategory,
  setCategoryEssential,
  setCategoryIndependentIncome,
  setCategoryExcludedFromRevenue,
  type CategoryImpact,
  type CategoryMerge,
  type CategoryType,
  type FinancialCategory,
} from '../api/categories'
import { categoryPath, groupCategories, isAvailable, searchGroups, type CategoryGroup } from '../categoryTree'
import { CategoryDefaults } from './CategoryDefaults'
import { CategoryMergeForm, CategoryMerges } from './CategoryMerge'
import { EssentialSuggestions } from './EssentialSuggestions'
import { ActionMenu, type Action } from './ui/ActionMenu'

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'Erro desconhecido.'
}

function firstError(errors: Record<string, string[]>): string {
  return Object.values(errors).flat()[0] ?? 'Não foi possível salvar a categoria.'
}

type ListState =
  | { kind: 'loading' }
  | { kind: 'loaded'; categories: FinancialCategory[] }
  | { kind: 'error'; message: string }

const sections: { type: CategoryType; title: string; singular: string }[] = [
  { type: 'Income', title: 'Receitas', singular: 'receita' },
  { type: 'Expense', title: 'Despesas', singular: 'despesa' },
]

/** Mensagem sobre uma ação numa categoria, com o que a justifica (registros vinculados, configurações ativas) e, se couber, a alternativa de inativar. */
interface Feedback {
  text: string
  lines?: string[]
  deactivate?: { category: FinancialCategory; hasSubcategories: boolean }
}

function referenceLines(impact: CategoryImpact): string[] {
  return impact.references.map((reference) => `${reference.label}: ${reference.count}`)
}

/**
 * Categorias do orçamento, separadas em receitas e despesas, com até dois níveis: a categoria principal e suas subcategorias (exibidas como
 * "Categoria / Subcategoria" nos formulários). Um orçamento novo já nasce com o catálogo padrão; os mais antigos recebem-no pela ação explícita
 * "Adicionar categorias padrão". Tudo é editável: criar, renomear, inativar e excluir (só sem vínculos). Nada é recriado automaticamente.
 */
export function Categories({ workspaceId }: { workspaceId: string }) {
  const [list, setList] = useState<ListState>({ kind: 'loading' })
  const [includeInactive, setIncludeInactive] = useState(false)
  const [reloadKey, setReloadKey] = useState(0)
  const [search, setSearch] = useState('')
  const [merged, setMerged] = useState<CategoryMerge | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    listCategories(workspaceId, includeInactive, controller.signal)
      .then((categories) => setList({ kind: 'loaded', categories }))
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setList({ kind: 'error', message: errorMessage(error) })
      })
    return () => controller.abort()
  }, [workspaceId, includeInactive, reloadKey])

  const reload = () => setReloadKey((n) => n + 1)

  return (
    <div className="categories">
      <h2>Categorias</h2>

      <div className="categories__tools">
        <CategoryDefaults workspaceId={workspaceId} onApplied={reload} />
        <EssentialSuggestions workspaceId={workspaceId} onMarked={reload} />
        <CategoryMerges workspaceId={workspaceId} latest={merged} onUndone={() => { setMerged(null); reload() }} />
      </div>

      <label className="categories__search">
        Buscar categoria
        <input type="search" value={search} onChange={(event) => setSearch(event.target.value)} placeholder="Ex.: mercado" autoComplete="off" />
      </label>
      <label className="checkbox">
        <input type="checkbox" checked={includeInactive} onChange={(event) => setIncludeInactive(event.target.checked)} />
        Mostrar categorias inativas
      </label>

      {list.kind === 'loading' && <p className="status status--pending">Carregando categorias…</p>}
      {list.kind === 'error' && <p className="status status--down">{list.message}</p>}
      {list.kind === 'loaded' && list.categories.length === 0 && (
        <p className="status status--pending" role="note">
          Este orçamento não tem categorias. Use "Adicionar categorias padrão" para começar com o catálogo sugerido, ou crie as suas abaixo.
        </p>
      )}
      {list.kind === 'loaded' && (
        <div className="categories__sections">
          {sections.map((section) => (
            <CategorySection
              key={section.type}
              workspaceId={workspaceId}
              {...section}
              categories={list.categories.filter((category) => category.type === section.type)}
              includeInactive={includeInactive}
              search={search}
              onChanged={reload}
              onMerged={(merge) => { setMerged(merge); reload() }}
            />
          ))}
        </div>
      )}
    </div>
  )
}

function CategorySection({
  workspaceId,
  type,
  title,
  singular,
  categories,
  includeInactive,
  search,
  onChanged,
  onMerged,
}: {
  workspaceId: string
  type: CategoryType
  title: string
  singular: string
  categories: FinancialCategory[]
  includeInactive: boolean
  search: string
  onChanged: () => void
  onMerged: (merge: CategoryMerge) => void
}) {
  const [name, setName] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [renamingId, setRenamingId] = useState<string | null>(null)
  const [feedback, setFeedback] = useState<Feedback | null>(null)
  const inputId = `category-new-${type}`
  const feedbackRef = useRef<HTMLDivElement>(null)
  const searching = search.trim().length > 0
  const groups = groupCategories(categories)
  const shown = searching ? searchGroups(groups, search) : groups

  // A ação sai de um menu que pode estar longe do aviso: traz o motivo para a vista.
  useEffect(() => {
    if (feedback) feedbackRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [feedback])

  const handleCreate = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const trimmed = name.trim()
    const invalid = nameProblem(trimmed)
    if (invalid) {
      setError(invalid)
      return
    }

    setBusy(true)
    setError(null)
    try {
      const result = await createCategory(workspaceId, trimmed, type)
      if (result.ok) {
        setName('')
        onChanged()
      } else setError(firstError(result.errors))
    } catch (failure: unknown) {
      setError(errorMessage(failure))
    } finally {
      setBusy(false)
    }
  }

  const handleToggle = async (category: FinancialCategory, hasSubcategories = false) => {
    const question = category.isActive
      ? `Desativar a categoria "${category.name}"? Ela deixa de aparecer na lista, mas o cadastro é preservado.` +
        (hasSubcategories ? ' As subcategorias ficam indisponíveis para novos registros; os registros existentes não mudam.' : '')
      : `Reativar a categoria "${category.name}"?`
    if (!window.confirm(question)) return

    setFeedback(null)
    try {
      const result = await updateCategory(workspaceId, category.id, category.name, !category.isActive)
      if (!result.ok) {
        setFeedback({
          text: firstError(result.errors),
          lines: result.blocked?.activeDependencies.map((dependency) => `Recorrência: ${dependency.description}`),
        })
      }
      onChanged()
    } catch (failure: unknown) {
      setFeedback({ text: errorMessage(failure) })
    }
  }

  const handleRevenueToggle = async (category: FinancialCategory) => {
    const exclude = !category.excludedFromRevenue
    const question = exclude
      ? `Marcar "${category.name}" como entrada que não é receita? Os lançamentos dela (e das subcategorias) continuam no saldo, mas saem de "Receitas" em todas as telas.`
      : `Voltar a contar "${category.name}" como receita?`
    if (!window.confirm(question)) return

    setFeedback(null)
    try {
      const result = await setCategoryExcludedFromRevenue(workspaceId, category, exclude)
      if (!result.ok) setFeedback({ text: firstError(result.errors) })
      onChanged()
    } catch (failure: unknown) {
      setFeedback({ text: errorMessage(failure) })
    }
  }

  // Sem confirmação: as duas marcas só mudam indicadores (cobertura da reserva e liberdade financeira) e se desfazem no mesmo botão.
  const handleMarkToggle = async (category: FinancialCategory) => {
    setFeedback(null)
    try {
      const result = category.type === 'Expense' ? await setCategoryEssential(workspaceId, category, !category.isEssential)
        : await setCategoryIndependentIncome(workspaceId, category, !category.isIndependentIncome)
      if (!result.ok) setFeedback({ text: firstError(result.errors) })
      onChanged()
    } catch (failure: unknown) {
      setFeedback({ text: errorMessage(failure) })
    }
  }

  const handleDelete = async (category: FinancialCategory, hasSubcategories = false) => {
    setFeedback(null)
    try {
      const impact = await getCategoryImpact(workspaceId, category.id)
      if (!impact.canDelete) {
        setFeedback(inUseFeedback(category, impact, hasSubcategories))
        return
      }
      const question =
        impact.subcategoryCount > 0
          ? `Excluir a categoria "${category.name}" e as suas ${impact.subcategoryCount} subcategorias? Nenhuma delas tem registros vinculados. Esta ação não pode ser desfeita.`
          : `Excluir "${category.name}"? Nenhum registro usa esta categoria. Esta ação não pode ser desfeita.`
      if (!window.confirm(question)) return

      const result = await deleteCategory(workspaceId, category.id, impact.subcategoryCount > 0)
      if (result.kind !== 'deleted') setFeedback(inUseFeedback(category, result.impact, hasSubcategories))
      onChanged()
    } catch (failure: unknown) {
      setFeedback({ text: errorMessage(failure) })
    }
  }

  return (
    <section className="category-section" aria-labelledby={`category-section-${type}`}>
      <h3 id={`category-section-${type}`}>{title}</h3>

      <form className="category-add" onSubmit={handleCreate} noValidate>
        <label htmlFor={inputId} className="visually-hidden">
          Nova categoria de {singular}
        </label>
        <input
          id={inputId}
          value={name}
          onChange={(event) => setName(event.target.value)}
          maxLength={CATEGORY_NAME_MAX_LENGTH}
          placeholder={`Nova categoria de ${singular}`}
          autoComplete="off"
          aria-invalid={Boolean(error)}
          aria-describedby={error ? `${inputId}-error` : undefined}
        />
        <button type="submit" className="button--primary" disabled={busy}>
          {busy ? 'Adicionando…' : 'Adicionar'}
        </button>
      </form>
      {error && (
        <p id={`${inputId}-error`} className="field-error" role="alert">
          {error}
        </p>
      )}
      {feedback && (
        <div ref={feedbackRef} className="field-error category-feedback" role="alert">
          <p>{feedback.text}</p>
          {feedback.lines && feedback.lines.length > 0 && (
            <ul>
              {feedback.lines.map((line) => (
                <li key={line}>{line}</li>
              ))}
            </ul>
          )}
          {feedback.deactivate && (
            <button type="button" onClick={() => void handleToggle(feedback.deactivate!.category, feedback.deactivate!.hasSubcategories)}>
              Inativar "{feedback.deactivate.category.name}"
            </button>
          )}
        </div>
      )}

      {type === 'Expense' && categories.length > 0 && !searching && (
        <p className="meta">Marque como essenciais as despesas que não podem parar, como moradia e mercado. A Saúde financeira mostra quantos meses delas a sua reserva cobre.</p>
      )}

      {categories.length === 0 ? (
        <p className="meta">Nenhuma categoria de {singular} {includeInactive ? '' : 'ativa '}cadastrada.</p>
      ) : shown.length === 0 ? (
        <p className="meta">Nenhuma categoria de {singular} com “{search.trim()}”.</p>
      ) : (
        <ul className="category-list">
          {shown.map((group) => (
            <CategoryGroupItem
              key={group.parentId}
              workspaceId={workspaceId}
              categories={categories}
              group={group}
              hasSubcategories={groups.some((full) => full.parentId === group.parentId && full.subs.length > 0)}
              searching={searching}
              type={type}
              renamingId={renamingId}
              setRenamingId={setRenamingId}
              onToggle={handleToggle}
              onRevenueToggle={handleRevenueToggle}
              onMarkToggle={handleMarkToggle}
              onDelete={handleDelete}
              onChanged={onChanged}
              onMerged={onMerged}
            />
          ))}
        </ul>
      )}
    </section>
  )
}

/** Impedimento de excluir: explica o vínculo e oferece inativar (que preserva o histórico) quando a categoria ainda está ativa. */
function inUseFeedback(category: FinancialCategory, impact: CategoryImpact, hasSubcategories: boolean): Feedback {
  const usedBy = impact.subcategoryCount > 0 ? 'ela ou alguma subcategoria dela' : 'ela'
  return {
    text:
      `Não é possível excluir "${category.name}": ${usedBy} já foi usada em registros. ` +
      'Os registros não são apagados nem reclassificados. Inative a categoria para preservar o histórico e tirá-la dos novos cadastros.',
    lines: referenceLines(impact),
    deactivate: category.isActive ? { category, hasSubcategories } : undefined,
  }
}

/** Nome de categoria: um por vez, sem listas separadas por vírgula ou ponto e vírgula. */
function nameProblem(name: string): string | null {
  if (name.length === 0) return 'Informe o nome da categoria.'
  if (/[,;]/.test(name)) return 'Cadastre uma categoria por vez: não use vírgula nem ponto e vírgula.'
  return null
}

function CategoryGroupItem({
  workspaceId,
  categories,
  group,
  hasSubcategories,
  searching,
  type,
  renamingId,
  setRenamingId,
  onToggle,
  onRevenueToggle,
  onMarkToggle,
  onDelete,
  onChanged,
  onMerged,
}: {
  workspaceId: string
  /** Todas as do tipo: são os destinos possíveis de uma fusão. */
  categories: FinancialCategory[]
  group: CategoryGroup
  /** A principal tem subcategorias, mesmo que a busca não as mostre: os avisos de desativar e excluir dependem disso. */
  hasSubcategories: boolean
  /** Com busca, o grupo fica aberto para mostrar o que foi encontrado. */
  searching: boolean
  type: CategoryType
  renamingId: string | null
  setRenamingId: (id: string | null) => void
  onToggle: (category: FinancialCategory, hasSubcategories?: boolean) => Promise<void>
  onRevenueToggle: (category: FinancialCategory) => Promise<void>
  onMarkToggle: (category: FinancialCategory) => Promise<void>
  onDelete: (category: FinancialCategory, hasSubcategories?: boolean) => Promise<void>
  onChanged: () => void
  onMerged: (merge: CategoryMerge) => void
}) {
  const { main, subs } = group
  const [adding, setAdding] = useState(false)
  const [mergingId, setMergingId] = useState<string | null>(null)
  const [expanded, setExpanded] = useState(false)
  const open = searching || expanded
  const subsId = `category-subs-${group.parentId}`

  const actionsOf = (category: FinancialCategory, isSub: boolean): Action[] => {
    const hasSubs = !isSub && hasSubcategories
    const actions: Action[] = [{ label: 'Renomear', onSelect: () => setRenamingId(category.id) }]
    if (!isSub && category.isActive) actions.push({ label: 'Nova subcategoria', onSelect: () => setAdding(true) })
    // A marca da principal vale para as subcategorias: enquanto ela existir, não há o que marcar em cada uma.
    if (category.type === 'Expense' && (!isSub || (main && !main.isEssential)))
      actions.push({ label: category.isEssential ? 'Desmarcar essencial' : 'Marcar essencial', onSelect: () => void onMarkToggle(category) })
    if (category.type === 'Income' && !category.excludedFromRevenue && (!isSub || (main && !main.isIndependentIncome)))
      actions.push({ label: category.isIndependentIncome ? 'Desmarcar renda independente' : 'Marcar renda independente', onSelect: () => void onMarkToggle(category) })
    if (!isSub && category.type === 'Income')
      actions.push({ label: category.excludedFromRevenue ? 'Contar como receita' : 'Não é receita', onSelect: () => void onRevenueToggle(category) })
    actions.push({ label: 'Juntar com outra', onSelect: () => setMergingId(category.id) })
    actions.push({ label: category.isActive ? 'Desativar' : 'Reativar', onSelect: () => void onToggle(category, hasSubs) })
    actions.push({ label: 'Excluir', destructive: true, onSelect: () => void onDelete(category, hasSubs) })
    return actions
  }

  const row = (category: FinancialCategory, isSub: boolean) =>
    renamingId === category.id ? (
      <RenameForm
        workspaceId={workspaceId}
        category={category}
        onDone={() => {
          setRenamingId(null)
          onChanged()
        }}
        onCancel={() => setRenamingId(null)}
      />
    ) : (
      <>
        <span className="category__name">
          {category.name}
          {!category.isActive && <span className="meta">{category.mergedIntoCategoryId ? ` (${mergedText(category)})` : ' (inativa)'}</span>}
          {category.isActive && isSub && !isAvailable(category) && (
            <span className="meta"> (indisponível: categoria principal inativa)</span>
          )}
          {category.excludedFromRevenue && <span className="meta"> (não é receita: fica no saldo, fora de Receitas)</span>}
          {category.isEssential && <span className="meta"> (essencial)</span>}
          {category.isIndependentIncome && <span className="meta"> (não depende do seu trabalho)</span>}
        </span>
        {!category.mergedIntoCategoryId && <ActionMenu label={category.name} actions={actionsOf(category, isSub)} />}
      </>
    )

  const mergedText = (category: FinancialCategory) => {
    const target = categories.find((other) => other.id === category.mergedIntoCategoryId)
    return target ? `junta com ${categoryPath(target)}` : 'junta com outra'
  }

  const mergeForm = (category: FinancialCategory) => mergingId === category.id && (
    <CategoryMergeForm workspaceId={workspaceId} category={category} categories={categories} onCancel={() => setMergingId(null)}
      onDone={(merge) => { setMergingId(null); onMerged(merge) }} />
  )

  return (
    <li className="category-group">
      {main ? (
        <div className={main.isActive ? 'category' : 'category category--inactive'}>
          {row(main, false)}
        </div>
      ) : (
        <div className="category category--inactive">
          <span className="category__name">
            {group.parentName}
            <span className="meta"> (principal inativa)</span>
          </span>
        </div>
      )}
      {subs.length > 0 && !searching && (
        <button type="button" className="category-group__toggle" aria-expanded={open} aria-controls={open ? subsId : undefined} aria-label={`Subcategorias de ${group.parentName}: ${subs.length}`} onClick={() => setExpanded((value) => !value)}>
          <span aria-hidden="true">{open ? '▾' : '▸'}</span>
          <span className="category-group__count">{subs.length}</span>
        </button>
      )}
      {main && mergeForm(main)}
      {main && adding && (
        <SubcategoryForm
          workspaceId={workspaceId}
          parent={main}
          type={type}
          onDone={() => {
            setAdding(false)
            setExpanded(true)
            onChanged()
          }}
          onCancel={() => setAdding(false)}
        />
      )}
      {open && subs.length > 0 && (
        <ul id={subsId} className="subcategory-list" aria-label={`Subcategorias de ${group.parentName}`}>
          {subs.map((sub) => (
            <li key={sub.id} className={sub.isActive ? 'category category--sub' : 'category category--sub category--inactive'}>
              {row(sub, true)}
              {mergeForm(sub)}
            </li>
          ))}
        </ul>
      )}
    </li>
  )
}

/** Cria uma subcategoria sob uma principal identificada na tela; o tipo é o da principal. */
function SubcategoryForm({
  workspaceId,
  parent,
  type,
  onDone,
  onCancel,
}: {
  workspaceId: string
  parent: FinancialCategory
  type: CategoryType
  onDone: () => void
  onCancel: () => void
}) {
  const [name, setName] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const inputId = `subcategory-new-${parent.id}`

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const trimmed = name.trim()
    const invalid = nameProblem(trimmed)
    if (invalid) {
      setError(invalid)
      return
    }
    setBusy(true)
    setError(null)
    try {
      const result = await createCategory(workspaceId, trimmed, type, parent.id)
      if (result.ok) onDone()
      else setError(firstError(result.errors))
    } catch (failure: unknown) {
      setError(errorMessage(failure))
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="category-add category-add--sub" onSubmit={handleSubmit} noValidate>
      <p className="meta category-add__parent">
        Subcategoria de <strong>{parent.name}</strong>
      </p>
      <label htmlFor={inputId} className="visually-hidden">
        Nova subcategoria de {parent.name}
      </label>
      <input
        id={inputId}
        value={name}
        onChange={(event) => setName(event.target.value)}
        maxLength={CATEGORY_NAME_MAX_LENGTH}
        placeholder={`Nova subcategoria de ${parent.name}`}
        autoComplete="off"
        autoFocus
        aria-invalid={Boolean(error)}
        aria-describedby={error ? `${inputId}-error` : undefined}
      />
      <span className="category__actions">
        <button type="submit" className="button--primary" disabled={busy}>
          {busy ? 'Adicionando…' : 'Adicionar subcategoria'}
        </button>
        <button type="button" onClick={onCancel} disabled={busy}>
          Cancelar
        </button>
      </span>
      {error && (
        <p id={`${inputId}-error`} className="field-error" role="alert">
          {error}
        </p>
      )}
    </form>
  )
}

function RenameForm({
  workspaceId,
  category,
  onDone,
  onCancel,
}: {
  workspaceId: string
  category: FinancialCategory
  onDone: () => void
  onCancel: () => void
}) {
  const [name, setName] = useState(category.name)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const inputId = `category-rename-${category.id}`

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const trimmed = name.trim()
    const invalid = nameProblem(trimmed)
    if (invalid) {
      setError(invalid)
      return
    }

    setBusy(true)
    setError(null)
    try {
      const result = await updateCategory(workspaceId, category.id, trimmed, category.isActive)
      if (result.ok) onDone()
      else setError(firstError(result.errors))
    } catch (failure: unknown) {
      setError(errorMessage(failure))
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="category-rename" onSubmit={handleSubmit} noValidate>
      <label htmlFor={inputId} className="visually-hidden">
        Novo nome de “{category.name}”
      </label>
      <input
        id={inputId}
        value={name}
        onChange={(event) => setName(event.target.value)}
        maxLength={CATEGORY_NAME_MAX_LENGTH}
        autoComplete="off"
        autoFocus
        aria-invalid={Boolean(error)}
        aria-describedby={error ? `${inputId}-error` : undefined}
      />
      <span className="category__actions">
        <button type="submit" className="button--primary" disabled={busy}>
          {busy ? 'Salvando…' : 'Salvar'}
        </button>
        <button type="button" onClick={onCancel} disabled={busy}>
          Cancelar
        </button>
      </span>
      {error && (
        <p id={`${inputId}-error`} className="field-error" role="alert">
          {error}
        </p>
      )}
    </form>
  )
}
