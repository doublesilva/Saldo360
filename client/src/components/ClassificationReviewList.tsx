import { useEffect, useMemo, useRef, useState } from 'react'
import { applyClassificationBatch, getClassificationReview, changePurchaseCategory, editLearnedMerchant, revokeLearnedMerchant, type ClassificationReview, type ClassificationReviewGroup, type ReviewItem, type ReviewKind } from '../api/pluggyAutomation'
import { listCategories, type FinancialCategory } from '../api/categories'
import { changeTransactionNature, recategorizeTransaction } from '../api/transactions'
import { changePurchaseNature } from '../api/creditCards'
import { expenseNatureLabels, expenseNatures, type ExpenseNature } from '../api/expenseNature'
import { toUserMessage } from '../api/apiErrors'
import { endOfMonth, startOfMonth, todayInSaoPaulo } from '../dates'
import { formatBrlDecimal, formatDate, sumMoneyDecimals } from '../money'
import { categoryPath } from '../categoryTree'
import { CategorySelect } from './CategorySelect'
import { NatureSuggestions } from './NatureSuggestions'
import { locatePage } from './decisionQueue/queueModel'
import { OperationalEmpty, OperationalError, OperationalLoading } from './OperationalFeedback'

type Load = { key: string; state: 'loading' } | { key: string; state: 'error'; error: unknown } | { key: string; state: 'loaded'; data: ClassificationReview }
interface Edit { nature: ExpenseNature; categoryId: string }

const PAGE_SIZE = 10
const rowKey = (item: ReviewItem) => `${item.action}:${item.recordId}`
const origin = (item: ReviewItem) => item.action === 'CardPurchase' ? `Cartão${item.cardName ? ` ${item.cardName}` : ''}` : item.action === 'Planned' ? 'Previsão' : `Conta${item.accountName ? ` ${item.accountName}` : ''}`

/** Resultado de uma gravação: algumas funções devolvem {ok:false, errors} em vez de lançar. */
function failure(result: unknown): string | null {
  if (typeof result !== 'object' || result === null || !('ok' in result) || (result as { ok: unknown }).ok !== false) return null
  const errors = (result as { errors?: Record<string, string[]> }).errors
  return Object.values(errors ?? {}).flat()[0] ?? 'Não foi possível salvar.'
}

/**
 * Revisão da classificação (R04): os mesmos registros que originam as contagens de "sem tipo de despesa" (período) e "sem categoria segura" (orçamento inteiro),
 * inclusive compras de cartão importadas. O tipo é editado por registro. A categoria também pode ser aplicada ao grupo exibido, após confirmação.
 */
export function ClassificationReviewList({ workspaceId, refreshKey = '', initial, onChanged, only, pageSize = PAGE_SIZE, onlyPage = 1 }: {
  workspaceId: string; refreshKey?: string; initial?: { kind: ReviewKind; from?: string; to?: string }; onChanged?: () => void
  /** Mostra só este registro (aberto pela fila "Requer sua decisão"); se ele já não estiver pendente, informa o estado atual e chama `onChanged` uma vez. */
  only?: string; pageSize?: number
  /** Página em que a fila leu o registro (dica para achá-lo sem varrer tudo). */
  onlyPage?: number
}) {
  const today = todayInSaoPaulo()
  const missingNotified = useRef(false)
  const savedMessage = useRef<HTMLParagraphElement>(null)
  const focusSaved = useRef(false)
  const [kind, setKind] = useState<ReviewKind>(initial?.kind ?? 'nature')
  const [from, setFrom] = useState(initial?.from ?? startOfMonth(today))
  const [to, setTo] = useState(initial?.to ?? endOfMonth(today))
  const [page, setPage] = useState(1)
  const [reload, setReload] = useState(0)
  const [categories, setCategories] = useState<FinancialCategory[] | null>(null)
  const [edits, setEdits] = useState<Record<string, Edit>>({})
  const [busy, setBusy] = useState<string | null>(null)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [saved, setSaved] = useState<string | null>(null)
  const [ruleEdit, setRuleEdit] = useState<{ postingId: string; categoryId: string; loadKey: string } | null>(null)
  const [batch, setBatch] = useState<{ group: ClassificationReviewGroup; categoryId: string; loadKey: string; learnMerchant: boolean; excluded: string[] } | null>(null)
  const invalidPeriod = kind === 'nature' && from > to
  const key = `${workspaceId}|${refreshKey}|${kind}|${from}|${to}|${page}|${reload}`
  const [loaded, setLoaded] = useState<Load>({ key, state: 'loading' })
  const visible: Load = loaded.key === key ? loaded : { key, state: 'loading' }

  useEffect(() => {
    const controller = new AbortController()
    listCategories(workspaceId, false, controller.signal).then(setCategories).catch(() => undefined)
    return () => controller.abort()
  }, [workspaceId, reload])

  useEffect(() => {
    if (invalidPeriod) return
    const controller = new AbortController()
    const request = only
      ? locatePage(next => getClassificationReview(workspaceId, { kind, page: next, pageSize }, controller.signal), found => found.items.some(item => item.recordId === only), onlyPage)
      : getClassificationReview(workspaceId, { kind, ...(kind === 'nature' ? { from, to } : {}), page, pageSize }, controller.signal)
    request
      .then(data => { if (!controller.signal.aborted) setLoaded({ key, state: 'loaded', data }) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setLoaded({ key, state: 'error', error }) })
    return () => controller.abort()
  }, [workspaceId, key, kind, from, to, page, invalidPeriod, pageSize, only, onlyPage])

  const loadedData = visible.state === 'loaded' ? visible.data : null
  const data = useMemo(() => loadedData && only ? { ...loadedData, items: loadedData.items.filter(item => item.recordId === only) } : loadedData, [loadedData, only])
  const missing = Boolean(only && data && data.items.length === 0)
  useEffect(() => {
    if (!missing || missingNotified.current) return
    missingNotified.current = true; onChanged?.()
  }, [missing, onChanged])
  // A sugestão confirmada sai da tela com o botão: o foco segue para o aviso, em vez de voltar ao início da página.
  useEffect(() => {
    if (!focusSaved.current) return
    focusSaved.current = false; savedMessage.current?.focus()
  }, [reload])
  const batchItems = batch?.group.items ?? null
  const batchIds = (batch?.group.postingIds ?? []).filter(id => !batch?.excluded.includes(id))
  const batchAmount = batchItems ? sumMoneyDecimals(batchItems.filter(item => batchIds.includes(item.postingId)).map(item => item.amount)) : batch?.group.amount ?? '0.00'
  const pathOf = (id: string) => { const found = categories?.find(category => category.id === id); return found && categoryPath(found) }
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1
  const editOf = (item: ReviewItem): Edit => edits[rowKey(item)] ?? { nature: item.expenseNature, categoryId: item.suggestedCategoryId ?? item.categoryId ?? '' }
  const setEdit = (item: ReviewItem, change: Partial<Edit>) => setEdits(current => ({ ...current, [rowKey(item)]: { ...editOf(item), ...change } }))

  const save = async (item: ReviewItem) => {
    const edit = editOf(item)
    const natureChanged = item.canChangeNature && edit.nature !== item.expenseNature
    const categoryChanged = item.canChangeCategory && edit.categoryId !== '' && edit.categoryId !== (item.categoryId ?? '')
    if (!natureChanged && !categoryChanged) { setErrors(current => ({ ...current, [rowKey(item)]: 'Escolha uma categoria ou um tipo de despesa diferente do atual.' })); return }
    setBusy(rowKey(item)); setSaved(null); setErrors(current => ({ ...current, [rowKey(item)]: '' }))
    try {
      if (categoryChanged) {
        const result = item.action === 'CardPurchase' && item.cardId ? await changePurchaseCategory(workspaceId, item.cardId, item.recordId, edit.categoryId) : await recategorizeTransaction(workspaceId, item.recordId, edit.categoryId)
        const problem = failure(result); if (problem) throw new Error(problem)
      }
      if (natureChanged) {
        const result = item.action === 'CardPurchase' && item.cardId ? await changePurchaseNature(workspaceId, item.cardId, item.recordId, edit.nature) : await changeTransactionNature(workspaceId, item.recordId, edit.nature)
        const problem = failure(result); if (problem) throw new Error(problem)
      }
      setSaved(`Classificação de "${item.description}" salva.`)
      setEdits(current => { const next = { ...current }; delete next[rowKey(item)]; return next })
      setReload(value => value + 1); onChanged?.()
    } catch (cause) {
      setErrors(current => ({ ...current, [rowKey(item)]: toUserMessage(cause) }))
    } finally { setBusy(null) }
  }

  const saveBatch = async () => {
    if (!batch || batchIds.length === 0 || batch.loadKey !== key || !batch.categoryId || busy !== null) return
    setBusy('batch'); setSaved(null); setErrors(current => ({ ...current, batch: '' }))
    try {
      const result = await applyClassificationBatch(workspaceId, batchIds, batch.categoryId, batchAmount, batch.learnMerchant)
      setSaved(`Categoria aplicada a ${result.applied} movimento(s). ${result.skippedChanged ? `${result.skippedChanged} movimento(s) mudaram e foram preservados.` : ''}`.trim())
      setBatch(null)
      setReload(value => value + 1); onChanged?.()
    } catch (cause) {
      setErrors(current => ({ ...current, batch: toUserMessage(cause) }))
    } finally { setBusy(null) }
  }

  const revokeRule = async (postingId: string, merchantName: string) => {
    if (busy !== null || !window.confirm(`Parar de reaproveitar a categoria de ${merchantName} nesta conta ou cartão?`)) return
    setBusy(postingId); setSaved(null); setErrors(current => ({ ...current, [postingId]: '' }))
    try {
      await revokeLearnedMerchant(workspaceId, postingId)
      setSaved('Aprendizado desativado. As categorias já gravadas foram preservadas.')
      setReload(value => value + 1); onChanged?.()
    } catch (cause) {
      setErrors(current => ({ ...current, [postingId]: toUserMessage(cause) }))
    } finally { setBusy(null) }
  }

  const saveRule = async () => {
    if (!ruleEdit?.categoryId || ruleEdit.loadKey !== key || busy !== null) return
    const { postingId, categoryId } = ruleEdit
    setBusy(postingId); setSaved(null); setErrors(current => ({ ...current, [postingId]: '' }))
    try {
      await editLearnedMerchant(workspaceId, postingId, categoryId)
      setSaved('Categoria aprendida atualizada para as próximas classificações.')
      setRuleEdit(null)
      setReload(value => value + 1); onChanged?.()
    } catch (cause) {
      setErrors(current => ({ ...current, [postingId]: toUserMessage(cause) }))
    } finally { setBusy(null) }
  }

  return <section className="card" aria-labelledby="classification-review-title" id="classification-review">
    <h3 id="classification-review-title">{only ? 'Revisão da classificação' : 'Revisar classificação'}</h3>
    {missing && <p role="status" className="notice">Este registro não está mais pendente: foi classificado agora, pela automação ou em outra aba. A fila foi atualizada.</p>}
    <p className="meta">Corrija a categoria e o tipo de despesa dos registros que ainda não têm classificação segura, inclusive compras de cartão importadas do banco. A sua escolha é guardada e não é desfeita por novas sincronizações nem pela IA.</p>
    {!only && <form className="automation-history__filters" onSubmit={event => event.preventDefault()} aria-label="Filtros da revisão">
      <label>O que revisar<select value={kind} onChange={event => { setKind(event.target.value as ReviewKind); setPage(1) }}>
        <option value="nature">Despesas sem tipo definido (fixa ou variável)</option>
        <option value="category">Importados do banco sem categoria segura</option></select></label>
      {kind === 'nature' && <>
        <label>De<input type="date" value={from} onChange={event => { setFrom(event.target.value); setPage(1) }} /></label>
        <label>Até<input type="date" value={to} onChange={event => { setTo(event.target.value); setPage(1) }} /></label>
      </>}
    </form>}
    {invalidPeriod && <p role="alert" className="field-error">O início do período não pode ser posterior ao fim.</p>}
    {data && !only && <p className="meta" role="status">{data.wholeBudget
      ? `Orçamento inteiro (sem recorte de mês): ${data.total} registro(s) importado(s) sem categoria segura.`
      : `Período de ${data.from ? formatDate(data.from) : ''} a ${data.to ? formatDate(data.to) : ''}: ${data.total} despesa(s) sem tipo definido que podem ser classificadas aqui.`}</p>}
    {data && !only && data.unclassifiableCount > 0 && <p className="notice notice--warning" role="status">
      {data.unclassifiableCount} despesa(s) do período (encargos e estornos de fatura, parcelas históricas ou dívidas) também estão sem tipo, mas não têm onde ser classificadas aqui: continuam explicitamente sem tipo e ficam fora das despesas fixas.</p>}
    {data && !only && kind === 'category' && data.groups?.length ? <details>
      <summary>Grupos de movimentos semelhantes</summary>
      <ul className="classification-review">
        {data.groups.map((group, index) => <li className="classification-review__item" key={`${group.accountLinkId}-${index}`}>
          <div className="classification-review__main"><strong>{group.description}</strong><span>{group.count} {group.isIncome ? 'entradas' : 'saídas'} · {formatBrlDecimal(group.amount)}</span></div>
          <div className="meta">{group.accountLabel ?? 'Conta integrada'} · Sem categoria segura{group.reason && group.reason !== 'Sem categoria segura' && <> · {group.reason}</>}{group.items && <> · Compras da mesma loja: confira cada uma antes de classificar</>}</div>
          {group.samples?.length && !group.items ? <details>
            <summary>Ver amostras do grupo</summary>
            <ul>{group.samples.map((sample, sampleIndex) => <li key={sampleIndex}>
              {formatDate(sample.date)} · {sample.description} · {formatBrlDecimal(sample.amount)}
            </li>)}</ul>
          </details> : null}
          {group.postingIds?.length ? <button type="button" disabled={busy !== null} onClick={() => {
            setErrors(current => ({ ...current, batch: '' }))
            setBatch({ group, categoryId: group.suggestedCategoryId ?? '', loadKey: key, learnMerchant: false, excluded: [] })
          }}>Revisar este grupo</button> : null}
        </li>)}
      </ul>
      {batch?.loadKey === key && <div className="classification-review__edit" aria-label="Prévia da classificação em lote">
        <p role="status">{batch.group.description} · {batchItems ? `${batchIds.length} de ${batch.group.count}` : batch.group.count} movimentos · {formatBrlDecimal(batchAmount)}</p>
        {batchItems && <fieldset className="classification-review__picks" disabled={busy !== null}>
          <legend>Movimentos que recebem a categoria</legend>
          <button type="button" onClick={() => setBatch({ ...batch, excluded: batchIds.length > 0 ? batch.group.postingIds ?? [] : [] })}>{batchIds.length > 0 ? 'Desmarcar todos' : 'Marcar todos'}</button>
          <ul>{batchItems.map(item => <li key={item.postingId}><label className="checkbox"><input type="checkbox" checked={batchIds.includes(item.postingId)}
            onChange={event => setBatch({ ...batch, excluded: event.target.checked ? batch.excluded.filter(id => id !== item.postingId) : [...batch.excluded, item.postingId] })} />
            <span>{formatDate(item.date)} · {item.description} · {formatBrlDecimal(item.amount)}{item.bankHint && <span className="meta"> · o banco indica: {item.bankHint}</span>}</span></label></li>)}</ul>
        </fieldset>}
        <div className="form-field"><label htmlFor="review-batch-category">Categoria do grupo</label>
          <CategorySelect id="review-batch-category" value={batch.categoryId} onChange={categoryId => setBatch({ ...batch, categoryId })} disabled={busy !== null || !categories}
            emptyLabel="Escolha uma categoria" categories={categories ?? []} type={batch.group.isIncome ? 'Income' : 'Expense'} /></div>
        {batch.group.suggestedCategoryId && batch.categoryId === batch.group.suggestedCategoryId && <p className="meta">Sugerida pelas suas escolhas anteriores em movimentos iguais. Confirme ou troque.</p>}
        {batch.group.canLearnMerchant && <label className="checkbox"><input type="checkbox" checked={batch.learnMerchant} disabled={busy !== null}
          onChange={event => setBatch({ ...batch, learnMerchant: event.target.checked })} /> Usar esta categoria nos próximos movimentos iguais desta conta ou cartão</label>}
        <button type="button" disabled={busy !== null || !batch.categoryId || batchIds.length === 0} onClick={() => void saveBatch()}>Confirmar classificação em lote</button>
        <button type="button" disabled={busy !== null} onClick={() => setBatch(null)}>Cancelar</button>
        {errors.batch && <p role="alert" className="field-error">{errors.batch}</p>}
      </div>}
    </details> : null}
    {saved && <p role="status" className="notice" ref={savedMessage} tabIndex={-1}>{saved}</p>}
    {data && !only && kind === 'category' && data.learnedMerchantRules?.length ? <details>
      <summary>Categorias aprendidas</summary>
      <ul className="classification-review">{data.learnedMerchantRules.map(rule => <li key={rule.postingId} className="classification-review__item">
        <strong>{rule.merchantName}</strong>
        <div className="meta">{rule.accountLabel ?? 'Conta integrada'} · {pathOf(rule.categoryId) ?? 'Categoria indisponível'}</div>
        {rule.description !== rule.merchantName && <div className="meta">{rule.description}</div>}
        {rule.taught === false
          ? <div className="meta">Aprendida das suas escolhas: {rule.matching} de {rule.total} movimentos iguais</div>
          : rule.taught && <div className="meta">Ensinada por você</div>}
        {ruleEdit?.postingId === rule.postingId && ruleEdit.loadKey === key ? <div className="classification-review__edit">
          <div className="form-field"><label htmlFor="review-rule-category">Nova categoria da regra</label>
            <CategorySelect id="review-rule-category" value={ruleEdit.categoryId} disabled={busy !== null} onChange={categoryId => setRuleEdit({ ...ruleEdit, categoryId })}
              emptyLabel="Escolha uma categoria" categories={categories ?? []} type="Expense" /></div>
          <button type="button" disabled={busy !== null || !ruleEdit.categoryId || ruleEdit.categoryId === rule.categoryId} onClick={() => void saveRule()}>Salvar categoria da regra</button>
          <button type="button" disabled={busy !== null} onClick={() => setRuleEdit(null)}>Cancelar</button>
        </div> : <button type="button" disabled={busy !== null || !categories} onClick={() => setRuleEdit({ postingId: rule.postingId, categoryId: rule.categoryId, loadKey: key })}>Editar regra</button>}
        <button type="button" disabled={busy !== null} onClick={() => void revokeRule(rule.postingId, rule.merchantName)}>Desativar aprendizado</button>
        {errors[rule.postingId] && <p role="alert" className="field-error">{errors[rule.postingId]}</p>}
      </li>)}</ul>
    </details> : null}
    {!invalidPeriod && data && !only && kind === 'nature' && data.from && data.to && data.natureSuggestions?.length ? <NatureSuggestions workspaceId={workspaceId} suggestions={data.natureSuggestions}
      from={data.from} to={data.to} onConfirmed={message => { setSaved(message); focusSaved.current = true; setReload(value => value + 1); onChanged?.() }} /> : null}
    {!invalidPeriod && visible.state === 'loading' && <OperationalLoading>Carregando a lista…</OperationalLoading>}
    {!invalidPeriod && visible.state === 'error' && <OperationalError error={visible.error} onRetry={() => setReload(value => value + 1)} />}
    {!invalidPeriod && data && !only && data.items.length === 0 && <OperationalEmpty>{kind === 'nature' ? 'Nenhuma despesa classificável sem tipo neste período.' : 'Nenhum lançamento importado aguardando categoria.'}</OperationalEmpty>}
    {!invalidPeriod && data && data.items.length > 0 && <>
      <ul className="classification-review">
        {data.items.map(item => {
          const edit = editOf(item)
          const id = rowKey(item).replace(':', '-')
          return <li key={rowKey(item)} className="classification-review__item">
            <div className="classification-review__main">
              <strong>{item.description}</strong>
              <span className="amount amount--negative">−{formatBrlDecimal(item.amount)}</span>
            </div>
            <p className="meta">{formatDate(item.date)} · {origin(item)}{item.imported ? ' · importado do banco' : ''} · categoria atual: {item.categoryPath ?? 'sem categoria'} · tipo atual: {expenseNatureLabels[item.expenseNature]}</p>
            <p className="meta">Alcance: {item.scope}.</p>
            {item.action === 'Planned' || (!item.canChangeNature && !item.canChangeCategory)
              ? <p className="meta">Esta classificação é editada na tela de origem.</p>
              : <div className="classification-review__edit">
                {item.canChangeNature && <label htmlFor={`${id}-nature`}>Tipo de despesa<select id={`${id}-nature`} value={edit.nature} onChange={event => setEdit(item, { nature: event.target.value as ExpenseNature })}>
                  {expenseNatures.map(nature => <option key={nature} value={nature}>{expenseNatureLabels[nature]}</option>)}</select></label>}
                {item.canChangeCategory && categories && <div className="form-field"><label htmlFor={`${id}-category`}>Categoria</label>
                  <CategorySelect id={`${id}-category`} value={edit.categoryId} onChange={categoryId => setEdit(item, { categoryId })} clearable
                    emptyLabel={item.categoryId ? 'Manter a atual' : 'Escolha uma categoria'} categories={categories} type="Expense" keepId={item.categoryId} /></div>}
                {item.suggestedCategoryId && edit.categoryId === item.suggestedCategoryId && <p className="meta">Categoria sugerida pelas suas escolhas anteriores em movimentos iguais. Salve para confirmar ou troque.</p>}
                <button type="button" disabled={busy !== null} onClick={() => void save(item)}>{busy === rowKey(item) ? 'Salvando…' : 'Salvar classificação'}</button>
              </div>}
            {errors[rowKey(item)] && <p role="alert" className="field-error">{errors[rowKey(item)]}</p>}
          </li>
        })}
      </ul>
      {!only && <nav className="automation-history__pager" aria-label="Paginação da revisão">
        <button type="button" disabled={page <= 1} onClick={() => setPage(value => value - 1)}>Anteriores</button>
        <span className="meta">Página {data.page} de {pages}</span>
        <button type="button" disabled={page >= pages} onClick={() => setPage(value => value + 1)}>Próximas</button>
      </nav>}
    </>}
  </section>
}
