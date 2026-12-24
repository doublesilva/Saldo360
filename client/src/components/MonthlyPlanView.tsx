import { useCallback, useEffect, useState } from 'react'
import { getMonthlyPlan, removePlanLine, type CopyResult, type LimitExecution, type MonthlyPlan, type PlanLine, type PlanLineKind, type PlanScopeChoice } from '../api/monthlyPlan'
import { createPlannedTransferFromPlanLine, listPlannedTransfers, plannedTransferStatusLabels, type PlannedTransfer } from '../api/plannedTransfers'
import type { PlanActualScope, PlanIndicator } from '../api/planActual'
import type { FinancialBudgetAlertStatus } from '../api/budgets'
import { listCategories, type FinancialCategory } from '../api/categories'
import { toUserMessage } from '../api/apiErrors'
import { formatMonthYear, todayInSaoPaulo } from '../dates'
import { OperationalError, OperationalLoading, OperationalPartial } from './OperationalFeedback'
import { CopyPlanDialog, PlanHistoryPanel, PlanLineForm } from './MonthlyPlanForms'
import { BudgetTracking } from './budget/BudgetTracking'
import { groupTitles, statusIcons, statusLabels } from './budget/budgetText'
import { dataReasonText } from './dataQualityText'
import { kindLabels, money, natureLabels, pendencyText, periodLabels, plannedMoney, sourceText } from './monthlyPlanText'
import '../PlanActual.css'
import '../MonthlyPlan.css'

type Panel =
  | { type: 'line'; kind: PlanLineKind; line?: PlanLine }
  | { type: 'copy' }
  | { type: 'history'; subjectId?: string; title: string }
type Load = { key: string; state: 'loading' } | { key: string; state: 'error'; error: unknown } | { key: string; state: 'loaded'; data: MonthlyPlan }

const percent = (value: string | null) => value === null ? null : `${value.replace('.', ',')}%`

/**
 * Visão mensal do planejamento: linhas planejadas e a realização do mês (que vem do Dashboard, não é recalculada aqui). As metas de gasto são definidas só na página Orçamento:
 * aqui aparecem para consulta, com o mesmo consumo daquela página e um atalho para editá-las (FINUX-45).
 */
export function MonthlyPlanView({ workspaceId, competence, scope, refreshKey, onScope, onChanged, onNavigateToBudgets }: {
  workspaceId: string; competence: string; scope: PlanScopeChoice; refreshKey: number; onScope: (choices: PlanActualScope) => void; onChanged: () => void
  onNavigateToBudgets?: (competence: string) => void
}) {
  const [reload, setReload] = useState(0)
  const key = `${workspaceId}|${competence}|${scope.kind}|${scope.accountId ?? ''}|${refreshKey}|${reload}`
  const [loaded, setLoaded] = useState<Load>({ key, state: 'loading' })
  const [categories, setCategories] = useState<FinancialCategory[]>([])
  const [forecasts, setForecasts] = useState<PlannedTransfer[] | null>(null)
  const [creating, setCreating] = useState<string | null>(null)
  const [panel, setPanel] = useState<Panel | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [failure, setFailure] = useState<string | null>(null)
  const visible: Load = loaded.key === key ? loaded : { key, state: 'loading' }

  useEffect(() => {
    const controller = new AbortController()
    getMonthlyPlan(workspaceId, competence, scope, controller.signal)
      .then(data => { if (!controller.signal.aborted) { setLoaded({ key, state: 'loaded', data }); onScope(data.scope) } })
      .catch((error: unknown) => { if (!controller.signal.aborted) setLoaded({ key, state: 'error', error }) })
    return () => controller.abort()
  }, [workspaceId, competence, scope, key]) // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    const controller = new AbortController()
    listCategories(workspaceId, true, controller.signal).then(items => { if (!controller.signal.aborted) setCategories(items) }).catch(() => undefined)
    return () => controller.abort()
  }, [workspaceId])

  // Só um mês com transferência planejada precisa saber se a previsão já existe; sem essa leitura, o botão não aparece.
  const hasTransfers = visible.state === 'loaded' && visible.data.lines.some(line => line.kind === 'Transfer')
  useEffect(() => {
    if (!hasTransfers) return
    const controller = new AbortController()
    const last = new Date(Date.UTC(Number(competence.slice(0, 4)), Number(competence.slice(5, 7)), 0)).toISOString().slice(0, 10)
    listPlannedTransfers(workspaceId, `${competence}-01`, last, false, controller.signal)
      .then(items => { if (!controller.signal.aborted) setForecasts(items) }).catch(() => { if (!controller.signal.aborted) setForecasts(null) })
    return () => controller.abort()
  }, [workspaceId, competence, hasTransfers, key])

  const refresh = useCallback(() => { setReload(value => value + 1); onChanged() }, [onChanged])
  const saved = (message: string) => { setPanel(null); setNotice(message); setFailure(null); refresh() }
  const run = async (task: () => Promise<unknown>, message: string) => {
    try { await task(); setNotice(message); setFailure(null); refresh() } catch (error) { setFailure(toUserMessage(error)); setNotice(null) }
  }

  if (visible.state === 'loading') return <OperationalLoading>Carregando o planejamento mensal…</OperationalLoading>
  if (visible.state === 'error') return <OperationalError error={visible.error} onRetry={() => setReload(value => value + 1)} />
  const plan = visible.data
  const accounts = plan.scope.accounts
  const allAccounts = plan.scope.kind === 'all'
  // A meta de gasto é do mês inteiro: numa conta só, “Não definido” contradiria a meta mostrada logo acima.
  const noExpensePlan = allAccounts ? 'Não definido' : 'Sem plano só desta conta'

  return <div className="monthly-plan">
    <p className="meta">{formatMonthYear(`${plan.competence}-01`)} · {periodLabels[plan.periodKind]} · {plan.scope.kind === 'all' ? 'Todas as contas' : plan.scope.accountName ? `${plan.scope.accountName}${plan.scope.accountScope ? ` · ${plan.scope.accountScope}` : ''}` : 'Conta'}</p>
    {plan.scope.primaryMissing && <p className="notice" role="status">Nenhuma conta principal definida: exibindo todas as contas.</p>}
    {!plan.execution.snapshotConsistent && <p className="notice notice--warning" role="status">Os dados mudaram durante a leitura. Atualize para ver um retrato consistente.</p>}
    {notice && <p className="status" role="status">{notice}</p>}
    {failure && <p className="status status--down" role="alert">{failure}</p>}

    <div className="monthly-plan__actions" role="group" aria-label="Ações do planejamento">
      <button type="button" className="button--primary" onClick={() => setPanel({ type: 'line', kind: 'Income' })}>Adicionar receita</button>
      <button type="button" className="button--primary" onClick={() => setPanel({ type: 'line', kind: 'Expense' })}>Adicionar despesa</button>
      <button type="button" onClick={() => setPanel({ type: 'line', kind: 'Transfer' })}>Planejar transferência</button>
      <button type="button" onClick={() => setPanel({ type: 'copy' })}>Copiar mês anterior</button>
      <button type="button" onClick={() => setPanel({ type: 'history', title: `Histórico de ${formatMonthYear(`${plan.competence}-01`)}` })}>Histórico do mês</button>
    </div>

    {panel?.type === 'line' && <PlanLineForm key={panel.line?.id ?? panel.kind} workspaceId={workspaceId} competence={plan.competence} kind={panel.kind} line={panel.line} accounts={accounts} categories={categories}
      onSaved={() => saved(panel.line ? 'Linha revisada. O valor original foi preservado no histórico.' : 'Linha adicionada ao planejamento.')} onCancel={() => setPanel(null)} />}
    {panel?.type === 'copy' && <CopyPlanDialog workspaceId={workspaceId} competence={plan.competence} onCancel={() => setPanel(null)}
      onCopied={(result: CopyResult) => saved(`Planejamento copiado: ${result.linesCopied} linha(s)${result.linesSkipped > 0 ? `; ${result.linesSkipped} linha(s) não puderam ser copiadas (conta ou categoria inativa)` : ''}${result.recalculatedHourlyLines.length > 0 ? `; ${result.recalculatedHourlyLines.length} receita(s) por hora tiveram os dias faturáveis limitados ao calendário do mês` : ''}.`)} />}
    {panel?.type === 'history' && <PlanHistoryPanel workspaceId={workspaceId} competence={plan.competence} subjectId={panel.subjectId} title={panel.title} onClose={() => setPanel(null)} />}

    {plan.pendencies.length > 0 && <section className="monthly-plan__pendencies" aria-label="Pendências do planejamento"><h3>Pendências</h3>
      <ul>{plan.pendencies.map(item => <li key={item.code}>{pendencyText[item.code] ?? item.code}{item.code !== 'NoPlan' ? ` (${item.count})` : ''}</li>)}</ul></section>}

    <section className="monthly-plan__section monthly-plan__goals" aria-labelledby="plan-goals-title">
      <div className="monthly-plan__goals-head">
        <h3 id="plan-goals-title">Metas do Orçamento</h3>
        {onNavigateToBudgets && <button type="button" onClick={() => onNavigateToBudgets(plan.competence)}>Editar no Orçamento</button>}
      </div>
      <p className="meta">As metas são definidas na página Orçamento e valem para o mês inteiro, não só para a conta escolhida aqui.</p>
      <BudgetTracking workspaceId={workspaceId} competence={plan.competence} refreshKey={refreshKey + reload} undefinedHint="Defina a meta na página Orçamento." />
      <GoalsTable plan={plan} />
    </section>

    <div className="plan-actual__grid">
      <ExecutionCard title="Receitas" ariaLabel="Receitas: planejado, projetado e realizado" indicator={plan.execution.income} realizedLabel="Recebido" />
      <ExecutionCard title="Despesas (consumo)" ariaLabel="Despesas: planejado, projetado e realizado" indicator={plan.execution.consumption} realizedLabel="Efetivo" undefinedText={noExpensePlan}
        undefinedNote={allAccounts ? undefined : 'A meta de gasto vale para o mês inteiro e está em Metas do Orçamento, acima.'} />
      <article className="card plan-card" aria-label="Resultado e reservas planejados"><header><h3>Resultado planejado</h3></header>
        <p className="plan-card__main"><small>Receita planejada − despesa planejada</small><strong>{plannedMoney(plan.planned.result)}</strong></p>
        <dl className="plan-card__facts">
          <div><dt>Receitas planejadas</dt><dd>{plannedMoney(plan.planned.income)}{plan.planned.incomeSource && <small> · {sourceText[plan.planned.incomeSource] ?? plan.planned.incomeSource}</small>}</dd></div>
          <div><dt>Despesas planejadas</dt><dd>{plan.planned.expense === null ? noExpensePlan : money(plan.planned.expense)}{plan.planned.expenseSource && <small> · {sourceText[plan.planned.expenseSource] ?? plan.planned.expenseSource}</small>}</dd></div>
          <div><dt>Reservas e provisões</dt><dd>{plan.planned.reserveLines > 0 ? money(plan.planned.reserve) : 'Não definido'}</dd></div>
          {plan.planned.transferCount > 0 && <div><dt>Transferências planejadas (saem · entram)</dt><dd>{money(plan.planned.transfersOut)} · {money(plan.planned.transfersIn)}</dd></div>}
        </dl>
        {plan.planned.result === null && plan.planned.income !== null && plan.planned.expense !== null && <p className="meta">Sem resultado: a receita planejada cobre só parte do mês, e a diferença entre elas enganaria.</p>}
        {!allAccounts && plan.planned.expense === null && <p className="meta">Sem resultado por conta: a meta de gasto não é dividida entre as contas.</p>}
        <p className="meta">Reservas e transferências ficam fora da comparação com o realizado: não são despesa nem receita consolidada.</p>
      </article>
    </div>

    <section className="monthly-plan__section" aria-labelledby="plan-lines-title">
      <h3 id="plan-lines-title">Receitas, despesas e transferências planejadas</h3>
      {plan.lines.length === 0 ? <p className="meta">Nenhuma linha neste mês{allAccounts ? '' : ' para a conta selecionada'}.</p> : <div className="monthly-plan__table-wrap"><table className="monthly-plan__table">
        <caption className="sr-only">Linhas do planejamento do mês</caption>
        <thead><tr><th scope="col">Descrição</th><th scope="col">Tipo</th><th scope="col">Conta</th><th scope="col">Categoria</th><th scope="col">Original</th><th scope="col">Vigente</th><th scope="col">Data esperada</th><th scope="col">Ações</th></tr></thead>
        <tbody>{plan.lines.map(line => <tr key={line.id}>
          <th scope="row" data-label="Descrição">{line.description}{line.hourly && <small> · {line.hourly.billableDays} dia(s) × {line.hourly.hoursPerDay} h × {money(line.hourly.hourlyRate)}/h{line.hourly.exceedsCalendar ? ` (calendário: ${line.hourly.businessDays} dias úteis)` : ''}</small>}</th>
          <td data-label="Tipo">{kindLabels[line.kind]}{line.nature ? ` · ${natureLabels[line.nature]}` : ''}</td>
          <td data-label="Conta">{line.kind === 'Transfer' ? `${line.accountName ?? '—'} → ${line.destinationAccountName ?? '—'}` : line.accountName ? `${line.accountName}${line.accountScope ? ` · ${line.accountScope}` : ''}${line.accountActive ? '' : ' (inativa)'}` : 'Consolidado'}</td>
          <td data-label="Categoria">{line.categoryName ?? '—'}</td>
          <td data-label="Original">{money(line.originalAmount)}</td>
          <td data-label="Vigente">{money(line.amount)}{line.revised && <small> · {line.difference.startsWith('-') ? '' : '+'}{money(line.difference)}</small>}</td>
          <td data-label="Data esperada">{line.expectedDate ? `${line.expectedDate.slice(8, 10)}/${line.expectedDate.slice(5, 7)}/${line.expectedDate.slice(0, 4)}` : '—'}</td>
          <td data-label="Ações" className="monthly-plan__row-actions">
            {line.kind === 'Transfer' && forecasts && <TransferForecast line={line} forecast={forecasts.find(item => item.planLineId === line.id)} busy={creating !== null}
              onCreate={() => { setCreating(line.id); void run(() => createPlannedTransferFromPlanLine(workspaceId, line.id), 'Previsão criada. Ela já entra no saldo projetado das duas contas.').finally(() => setCreating(null)) }} />}
            <button type="button" onClick={() => setPanel({ type: 'line', kind: line.kind, line })}>Revisar</button>
            <button type="button" onClick={() => setPanel({ type: 'history', subjectId: line.id, title: `Histórico · ${line.description}` })}>Histórico</button>
            <button type="button" onClick={() => { if (window.confirm(`Remover “${line.description}” do planejamento? O histórico será preservado.`)) void run(() => removePlanLine(workspaceId, line.id), 'Linha removida.') }}>Remover</button>
          </td>
        </tr>)}</tbody>
      </table></div>}
    </section>

    {!plan.execution.coverage.complete && <OperationalPartial reasons={plan.execution.coverage.reasons} />}
  </div>
}

/** O plano é meta; a previsão é o que entra na projeção. Aqui a linha vira previsão, uma única vez, e passa a mostrar a que foi criada. */
function TransferForecast({ line, forecast, busy, onCreate }: { line: PlanLine; forecast?: PlannedTransfer; busy: boolean; onCreate: () => void }) {
  if (forecast) return <small>Previsão de {money(forecast.amount)}: {plannedTransferStatusLabels[forecast.status].toLowerCase()}</small>
  if (!line.expectedDate) return <small>Informe a data esperada para criar a previsão.</small>
  return line.expectedDate < todayInSaoPaulo() ? null : <button type="button" disabled={busy} onClick={onCreate}>Criar previsão</button>
}

/**
 * Metas de grupo e de categoria com o consumo da página Orçamento: consumido (conta e cartão) + previsto a mais = projetado. Cada meta olha o mesmo gasto por um ângulo
 * (uma compra fixa no cartão conta nas três), por isso não há linha de total.
 */
function GoalsTable({ plan }: { plan: MonthlyPlan }) {
  const goals: { id: string; title: string; note?: string; amount: string; run: LimitExecution | null }[] = [
    ...plan.budgetGoals.map(goal => ({ id: goal.targetId, title: groupTitles[goal.target], amount: goal.amount, run: goal.execution })),
    ...plan.categoryLimits.map(limit => ({
      id: limit.targetId, title: limit.categoryName, amount: limit.amount, run: limit.execution,
      note: limit.itemizedAboveLimit ? `linhas planejadas somam ${money(limit.itemizedAmount)}` : undefined,
    })),
  ]
  if (goals.length === 0) return <p className="meta">Nenhuma meta por grupo ou categoria neste mês.</p>
  return <>
    <div className="monthly-plan__table-wrap" role="region" aria-label="Metas do Orçamento e consumo do mês" tabIndex={0}><table className="monthly-plan__table">
      <caption className="sr-only">Metas do Orçamento e consumo do mês</caption>
      <thead><tr><th scope="col">Grupo ou categoria</th><th scope="col">Meta</th><th scope="col">Consumo</th><th scope="col">Previsto adicional</th><th scope="col">Projetado</th><th scope="col">Disponível projetado</th><th scope="col">Situação</th></tr></thead>
      <tbody>{goals.map(({ id, title, note, amount, run }) => <tr key={id}>
        <th scope="row" data-label="Grupo ou categoria"><span>{title}{note && <small className="monthly-plan__warn">{note}</small>}</span></th>
        <td data-label="Meta">{money(amount)}</td>
        <td data-label="Consumo">{run ? <span>{money(run.consumed)}<small>conta {money(run.realized)} + cartão {money(run.cardCommitted)}</small></span> : '—'}</td>
        <td data-label="Previsto adicional">{run ? money(run.committed) : '—'}</td>
        <td data-label="Projetado">{run ? <span>{money(run.projected)}{percent(run.percent) && <small>{percent(run.percent)} da meta</small>}</span> : '—'}</td>
        <td data-label="Disponível projetado">{run ? money(run.available) : '—'}</td>
        <td data-label="Situação">{run ? <GoalStatus run={run} /> : '—'}</td>
      </tr>)}</tbody>
    </table></div>
    <p className="meta">O mesmo gasto pode contar em mais de uma meta (fixa, cartão e categoria); por isso elas não são somadas.</p>
  </>
}

function GoalStatus({ run }: { run: LimitExecution }) {
  const status = run.consumedStatus as FinancialBudgetAlertStatus
  return <span><span aria-hidden="true">{statusIcons[status]}</span> {statusLabels[status] ?? run.consumedStatus}
    {run.consumedStatus !== 'Exceeded' && run.status === 'Exceeded' && <small className="monthly-plan__warn">excederia em {money(run.exceeded)} com o previsto</small>}</span>
}

function ExecutionCard({ title, ariaLabel, indicator, realizedLabel, undefinedText = 'Não definido', undefinedNote }: { title: string; ariaLabel: string; indicator: PlanIndicator; realizedLabel: string; undefinedText?: string; undefinedNote?: string }) {
  const defined = indicator.plannedState === 'Defined'
  return <article className="card plan-card" aria-label={ariaLabel}><header><h3>{title}</h3></header>
    <p className="plan-card__main" aria-label={realizedLabel}><small>{realizedLabel}</small><strong>{money(indicator.realized)}</strong></p>
    <dl className="plan-card__facts">
      <div><dt>Planejado</dt><dd>{defined ? money(indicator.planned) : undefinedText}</dd></div>
      <div><dt>Projetado</dt><dd>{money(indicator.projected)}</dd></div>
      <div><dt>Pendente</dt><dd>{money(indicator.pending)}</dd></div>
      {defined && indicator.realizedDifference !== null && <div><dt>Desvio do realizado</dt><dd>{money(indicator.realizedDifference)}</dd></div>}
      {defined && indicator.projectedDifference !== null && <div><dt>Desvio do projetado</dt><dd>{money(indicator.projectedDifference)}</dd></div>}
      {defined && indicator.projectedPercent !== null && <div><dt>Projetado do planejado</dt><dd>{percent(indicator.projectedPercent)}</dd></div>}
    </dl>
    {!defined && undefinedNote && <p className="meta">{undefinedNote}</p>}
    {defined && indicator.plannedSource && <p className="meta">Planejado: {sourceText[indicator.plannedSource] ?? indicator.plannedSource}.{indicator.reasons.includes('PlannedBaseIncomplete') && ` ${dataReasonText.PlannedBaseIncomplete}`}</p>}
  </article>
}
