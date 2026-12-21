import { useState, type FormEvent } from 'react'
import { Tag } from '../ui/Tag'
import { FinancialAmount } from '../FinancialAmount'
import { archiveBudgetTarget, updateBudgetTarget, type FinancialBudgetTarget, type FinancialBudgetTargetExecution } from '../../api/budgets'
import { decimalToInput, formatBrlDecimal, formatBrlExact, parseAmount } from '../../money'
import { percentText } from '../overview/overviewText'
import { BudgetBar } from '../ui/BudgetBar'
import { ActionMenu } from '../ui/ActionMenu'
import { BudgetComposition } from './BudgetComposition'
import { groupHints, statusIcons, statusLabels } from './budgetText'

function firstError(errors: Record<string, string[]>): string {
  return Object.values(errors).flat()[0] ?? 'Verifique os dados informados.'
}

/**
 * Uma meta: limite, consumido e quanto está disponível (ou excedido). Previsto adicional e projeção ficam numa linha complementar. O estado vem em texto
 * (nunca só por cor) e dados incompletos são ditos, em vez de virarem "zero".
 */
export function BudgetTargetCard({ workspaceId, budgetId, target, run, title, canEdit, open, version, onToggle, onChanged, onNotice, onReviewClassification }: {
  workspaceId: string; budgetId: string; target: FinancialBudgetTarget; run: FinancialBudgetTargetExecution; title: string; canEdit: boolean
  open: boolean; version: number; onToggle: () => void; onChanged: () => void; onNotice: (notice: string | null) => void; onReviewClassification?: () => void
}) {
  const [editing, setEditing] = useState(false)
  const [busy, setBusy] = useState(false)
  const exceeded = run.status === 'Exceeded'
  const noMovement = run.consumed === '0.00' && run.committed === '0.00'
  const zeroLimit = run.planned === '0.00'
  const projectedOver = !exceeded && run.projectedStatus === 'Exceeded'

  return <article className={`budget-target${exceeded ? ' budget-target--exceeded' : ''}`} aria-label={`Meta ${title}`}>
    <div className="budget-target__header">
      <div><h3>{title}{target.category && !target.category.isActive && <span className="meta"> (inativa)</span>}</h3><span className="meta">Meta {formatBrlDecimal(run.planned)}</span></div>
      {run.coverage.noCards
        ? <Tag tone="warning">Sem cartões cadastrados</Tag>
        : <Tag tone={run.status === 'Exceeded' ? 'danger' : run.status === 'WithinBudget' ? 'neutral' : 'warning'}><span aria-hidden="true">{statusIcons[run.status]}</span> {statusLabels[run.status]}</Tag>}
    </div>
    <div className="budget-target__values">
      <span>Consumo <FinancialAmount as="strong" value={run.consumed} /></span>
      <span>{exceeded ? 'Excedido em' : 'Disponível'} <FinancialAmount as="strong" value={exceeded ? run.exceededAmount : run.available} /></span>
    </div>
    <BudgetBar label={`Consumo de ${title}`} realized={run.consumed} projected={run.projectedConsumption} target={run.planned} percent={run.consumptionPercentage}
      exceeded={exceeded || run.projectedStatus === 'Exceeded'} valueText={run.consumptionPercentage === null ? 'sem referência percentual' : `${percentText(run.consumptionPercentage)} da meta`} />
    <p className="meta budget-target__percent">{run.consumptionPercentage === null ? 'Sem referência' : `${percentText(run.consumptionPercentage)} da meta`}</p>
    {zeroLimit && <p className="meta">Meta zero: qualquer consumo passa da meta.</p>}
    {run.coverage.noCards
      ? <p className="notice" role="status">Nenhum cartão cadastrado: não há consumo de cartões para medir (isto não é um zero confirmado).</p>
      : noMovement && <p className="meta">Sem movimento nesta competência.</p>}
    {(run.committed !== '0.00' || projectedOver) && <p className="budget-target__extra meta">
      Previsto adicional {formatBrlDecimal(run.committed)} · projetado {formatBrlDecimal(run.projectedConsumption)}
      {run.projectedStatus === 'Exceeded' ? ` · excederia em ${formatBrlDecimal(run.exceededProjected)}` : ` · disponível projetado ${formatBrlDecimal(run.availableProjected)}`}
    </p>}
    {run.coverage.estimatedCompetenceCount > 0 && <p className="notice" role="status">Dados incompletos: {run.coverage.estimatedCompetenceCount} compra(s) de cartão com competência estimada (sem a fatura do banco). Abra a composição para identificá-las.</p>}
    {run.coverage.undefinedNatureCount > 0 && <p className="notice" role="status">
      {run.coverage.undefinedNatureCount} despesa(s) do mês sem tipo definido ({formatBrlDecimal(run.coverage.undefinedNatureAmount)}) não entram nas fixas.{' '}
      {onReviewClassification && <button type="button" className="button--link" onClick={onReviewClassification}>Revisar classificação</button>}
    </p>}
    {(run.coverage.unclassifiableCount ?? 0) > 0 && <p className="notice" role="status">
      {run.coverage.unclassifiableCount} despesa(s) do mês (encargos ou estornos de fatura, parcelas históricas ou dívidas) também estão sem tipo, mas não têm onde ser classificadas: continuam sem tipo e fora das fixas.
    </p>}
    <p className="meta budget-target__hint">{groupHints[target.groupingType]}</p>
    {editing && canEdit
      ? <TargetEditForm workspaceId={workspaceId} budgetId={budgetId} target={target} title={title} onDone={() => { setEditing(false); onChanged() }} onCancel={() => setEditing(false)} onError={onNotice} />
      : <div className="budget-target__actions">
        <button type="button" aria-expanded={open} onClick={onToggle}>{open ? 'Fechar composição' : 'Abrir composição'}</button>
        {canEdit && <ActionMenu label={`meta ${title}`} actions={[
          { label: 'Editar', onSelect: () => setEditing(true) },
          { label: 'Arquivar meta', destructive: true, disabled: busy, onSelect: () => {
            if (!window.confirm(`Arquivar a meta ${title} (${formatBrlExact(target.plannedAmount)})? Isso retira a meta do orçamento, sem cancelar despesas.`)) return
            setBusy(true)
            void archiveBudgetTarget(workspaceId, budgetId, target.id).then((result) => result.ok ? onChanged() : onNotice(result.message)).finally(() => setBusy(false))
          } },
        ]} />}
      </div>}
    {open && <BudgetComposition workspaceId={workspaceId} budgetId={budgetId} targetId={target.id} version={version} onReviewClassification={onReviewClassification} />}
  </article>
}

function TargetEditForm({ workspaceId, budgetId, target, title, onDone, onCancel, onError }: {
  workspaceId: string; budgetId: string; target: FinancialBudgetTarget; title: string; onDone: () => void; onCancel: () => void; onError: (message: string) => void
}) {
  const [amount, setAmount] = useState(() => decimalToInput(target.plannedAmount))
  const [busy, setBusy] = useState(false)
  const submit = async (event: FormEvent) => {
    event.preventDefault()
    const parsed = parseAmount(amount, 'O limite')
    if (parsed.kind !== 'ok') return onError(parsed.kind === 'invalid' ? parsed.message : 'Informe o valor do limite.')
    setBusy(true)
    try {
      const result = await updateBudgetTarget(workspaceId, budgetId, target.id, target.name, parsed.text)
      if (result.ok) onDone(); else onError(firstError(result.errors))
    } catch (failure: unknown) { onError(failure instanceof Error ? failure.message : 'Erro desconhecido.') } finally { setBusy(false) }
  }
  return <form className="budget-target-edit" onSubmit={submit} noValidate>
    <label htmlFor={`target-${target.id}`}>Valor do limite de {title}</label>
    <input id={`target-${target.id}`} inputMode="decimal" value={amount} onChange={(event) => setAmount(event.target.value)} />
    <button type="submit" className="button--primary" disabled={busy}>Salvar</button>
    <button type="button" onClick={onCancel} disabled={busy}>Cancelar</button>
  </form>
}
