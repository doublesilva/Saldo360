import { useEffect, useRef, useState } from 'react'
import {
  listCategoryMerges, mergeCategory, previewCategoryMerge, undoCategoryMerge,
  type CategoryMerge, type CategoryMergePreview, type FinancialCategory, type MergeGoals,
} from '../api/categories'
import { CategorySelect } from './CategorySelect'

const message = (error: unknown) => (error instanceof Error ? error.message : 'Erro desconhecido.')
const records = (count: number) => `${count} ${count === 1 ? 'registro' : 'registros'}`

/**
 * Juntar uma categoria em outra: escolhe o destino, mostra o que muda e só então confirma. A troca é só da categoria; valores, datas e totais por mês não mudam,
 * e a fusão pode ser desfeita.
 */
export function CategoryMergeForm({ workspaceId, category, categories, onDone, onCancel }: {
  workspaceId: string
  category: FinancialCategory
  categories: FinancialCategory[]
  onDone: (merge: CategoryMerge) => void
  onCancel: () => void
}) {
  const [targetId, setTargetId] = useState('')
  const [preview, setPreview] = useState<CategoryMergePreview | null>(null)
  const [previewKey, setPreviewKey] = useState(0)
  const [goals, setGoals] = useState<MergeGoals | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const root = useRef<HTMLElement>(null)
  const fieldId = `category-merge-${category.id}`

  // O pedido sai de um menu: leva a pessoa ao campo que ele abriu.
  useEffect(() => { root.current?.querySelector('input')?.focus() }, [])

  useEffect(() => {
    if (!targetId) return
    const controller = new AbortController()
    previewCategoryMerge(workspaceId, category.id, targetId, controller.signal)
      .then(setPreview)
      .catch((failure: unknown) => { if (!controller.signal.aborted) setError(message(failure)) })
    return () => controller.abort()
  }, [workspaceId, category.id, targetId, previewKey])

  const choose = (id: string) => { setTargetId(id); setPreview(null); setGoals(null); setError(null) }

  const confirm = async (current: CategoryMergePreview) => {
    setBusy(true)
    setError(null)
    try {
      onDone(await mergeCategory(workspaceId, category.id, targetId, current.totalRecords, current.goalsChoiceRequired ? goals : null))
    } catch (failure: unknown) {
      // Nada foi alterado. Refaz a prévia: a causa mais comum é um registro novo.
      setError(message(failure))
      setPreview(null)
      setPreviewKey((n) => n + 1)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section ref={root} className="category-merge" aria-label={`Juntar ${category.name} com outra categoria`}>
      <div className="form-field">
        <label htmlFor={fieldId}>Juntar “{category.name}” com</label>
        <CategorySelect id={fieldId} categories={categories.filter((other) => other.id !== category.id)} type={category.type} value={targetId} onChange={choose} emptyLabel="Escolha a categoria que fica" />
      </div>
      {error && <p className="field-error" role="alert">{error}</p>}
      {targetId && !preview && !error && <p className="status status--pending">Contando o que muda…</p>}
      {preview?.blocker && <p className="field-error" role="alert">{preview.blocker}</p>}
      {preview && !preview.blocker && <PreviewDetails preview={preview} goals={goals} onGoals={setGoals} name={fieldId} />}
      <div className="category__actions">
        {preview && !preview.blocker && (
          <button type="button" className="button--primary" disabled={busy || (preview.goalsChoiceRequired && !goals)} onClick={() => void confirm(preview)}>
            {busy ? 'Juntando…' : 'Juntar categorias'}
          </button>
        )}
        <button type="button" onClick={onCancel} disabled={busy}>Cancelar</button>
      </div>
    </section>
  )
}

function PreviewDetails({ preview, goals, onGoals, name }: { preview: CategoryMergePreview; goals: MergeGoals | null; onGoals: (goals: MergeGoals) => void; name: string }) {
  const { source, target } = preview
  return (
    <>
      {preview.totalRecords === 0
        ? <p>Nenhum registro usa “{source.label}”. Ela só deixa de aparecer nos cadastros.</p>
        : (
          <>
            <p>{preview.totalRecords === 1 ? '1 registro passa' : `${preview.totalRecords} registros passam`} de “{source.label}” para “{target.label}”:</p>
            <dl className="category-merge__changes">
              {preview.changes.map((change) => <div key={change.source} style={{ display: 'contents' }}><dt>{change.label}</dt><dd>{change.count}</dd></div>)}
            </dl>
          </>
        )}
      {preview.officialInvoiceRecords > 0 && (
        <p className="meta">Desses, {preview.officialInvoiceRecords} {preview.officialInvoiceRecords === 1 ? 'está' : 'estão'} em faturas fechadas. Neles muda só a categoria, nunca o valor, a data ou a fatura.</p>
      )}
      {source.isEssential !== target.isEssential && (
        <p className="meta">“{target.label}” {target.isEssential ? 'é essencial: esses gastos passam a contar' : 'não é essencial: esses gastos deixam de contar'} na cobertura da reserva.</p>
      )}
      {source.isIndependentIncome !== target.isIndependentIncome && (
        <p className="meta">“{target.label}” {target.isIndependentIncome ? 'é renda independente do trabalho: essas entradas passam a contar' : 'não é renda independente do trabalho: essas entradas deixam de contar'} em Liberdade financeira.</p>
      )}
      {preview.goalsChoiceRequired && (
        <fieldset>
          <legend>As duas têm meta. Qual continua valendo?</legend>
          <label><input type="radio" name={name} checked={goals === 'Target'} onChange={() => onGoals('Target')} /> A de “{target.label}”</label>
          <label><input type="radio" name={name} checked={goals === 'Source'} disabled={!preview.canKeepSourceGoals} onChange={() => onGoals('Source')} /> A de “{source.label}”</label>
          <p className="meta">{preview.canKeepSourceGoals ? '' : 'A meta de cima é a única opção porque o mesmo gasto contaria duas vezes. '}A outra meta sai de todos os meses e volta se você desfizer.</p>
        </fieldset>
      )}
      <p className="meta">Os totais de cada mês não mudam. A classificação automática passa a usar “{target.label}”. Você pode desfazer depois.</p>
    </>
  )
}

/** Fusões em vigor, com o desfazer. A que acabou de ser feita aparece direto; as demais, ao abrir. */
export function CategoryMerges({ workspaceId, latest, onUndone }: { workspaceId: string; latest: CategoryMerge | null; onUndone: () => void }) {
  const [merges, setMerges] = useState<CategoryMerge[] | null>(null)
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [result, setResult] = useState<string | null>(null)
  const notice = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (!open) return
    let current = true
    listCategoryMerges(workspaceId).then((list) => { if (current) setMerges(list) }).catch((failure: unknown) => { if (current) setError(message(failure)) })
    return () => { current = false }
  }, [workspaceId, open, latest])

  // A fusão é confirmada no meio da lista: traz o resultado e o "Desfazer" para a vista.
  useEffect(() => { if (latest) notice.current?.scrollIntoView?.({ block: 'nearest' }) }, [latest])

  const undo = async (merge: CategoryMerge) => {
    setBusy(true)
    setError(null)
    setResult(null)
    try {
      const { restored, kept } = await undoCategoryMerge(workspaceId, merge.id)
      setResult(`Fusão desfeita: ${records(restored)} de volta em “${merge.source}”.${kept > 0 ? ` ${records(kept)} não ${kept === 1 ? 'voltou' : 'voltaram'}, por ter mudado de categoria ou sido excluído depois.` : ''}`)
      setMerges((list) => list?.filter((other) => other.id !== merge.id) ?? null)
      setOpen(false)
      onUndone()
    } catch (failure: unknown) {
      setError(message(failure))
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <div className="category-defaults">
        <button type="button" aria-expanded={open} onClick={() => { setOpen(!open); setError(null) }}>Fusões feitas</button>
        {open && (
          <div className="category-defaults__preview" role="region" aria-label="Fusões feitas">
            {!merges && !error && <p className="status status--pending">Carregando fusões…</p>}
            {merges?.length === 0 && <p className="meta">Nenhuma fusão em vigor. Para juntar duas categorias, use “Juntar com outra” no menu de uma delas.</p>}
            {merges && merges.length > 0 && (
              <ul className="essential-suggestions">
                {merges.map((merge) => (
                  <li key={merge.id}>
                    <span>
                      “{merge.source}” em “{merge.target}”
                      <span className="meta">{records(merge.recordCount)} em {new Date(merge.createdAt).toLocaleDateString('pt-BR')}{merge.undoBlocker ? `. ${merge.undoBlocker}` : ''}</span>
                    </span>
                    {!merge.undoBlocker && <button type="button" disabled={busy} aria-label={`Desfazer a fusão de ${merge.source}`} onClick={() => void undo(merge)}>Desfazer</button>}
                  </li>
                ))}
              </ul>
            )}
          </div>
        )}
      </div>
      {((latest && !open) || result || error) && (
        <div ref={notice} className="category-merges__latest">
          {error && <p className="field-error" role="alert">{error}</p>}
          {latest && !open
            ? <>
                <p className="status status--ok" role="status">“{latest.source}” foi juntada a “{latest.target}”: {records(latest.recordCount)}.</p>
                <button type="button" disabled={busy} onClick={() => void undo(latest)}>Desfazer fusão</button>
              </>
            : result && <p className="status status--ok" role="status">{result}</p>}
        </div>
      )}
    </>
  )
}
