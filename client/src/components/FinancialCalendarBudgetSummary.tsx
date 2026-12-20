import { useEffect, useMemo, useRef, useState } from 'react'
import { getBudgetExecution, listBudgets, type FinancialBudget, type FinancialBudgetAlertStatus, type FinancialBudgetExecution } from '../api/budgets'
import { getBudgetSummary, type BudgetControlTotal, type BudgetSummary } from '../api/overview'
import { formatMonthYear } from '../dates'
import { formatBrlDecimal } from '../money'

// A situação do orçamento vem do mesmo cálculo do Orçamento e da Visão Geral (orçamento PF efetivo: padrão herdado ou meta do mês). As metas de categoria
// registradas à parte no mês, quando existem, aparecem como alertas abaixo do total.
type LoadState =
  | { kind: 'loading'; requestKey: string }
  | { kind: 'loaded'; requestKey: string; summary: BudgetSummary; budget: FinancialBudget | null; execution: FinancialBudgetExecution | null }
  | { kind: 'error'; requestKey: string; message: string }

const severity: Record<FinancialBudgetAlertStatus, number> = {
  Exceeded: 0,
  LimitReached: 1,
  ApproachingLimit: 2,
  WithinBudget: 3,
}

const statusLabels: Record<FinancialBudgetAlertStatus, string> = {
  WithinBudget: 'Dentro do orçamento',
  ApproachingLimit: 'Atenção',
  LimitReached: 'Limite atingido',
  Exceeded: 'Orçamento excedido',
}

const statusIcons: Record<FinancialBudgetAlertStatus, string> = {
  WithinBudget: '✓',
  ApproachingLimit: '!',
  LimitReached: '●',
  Exceeded: '×',
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'Erro desconhecido.'
}

export function FinancialCalendarBudgetSummary({
  workspaceId,
  competence,
  refreshKey = 0,
  onNavigateToBudgets,
}: {
  workspaceId: string
  competence: string
  refreshKey?: number
  onNavigateToBudgets: (competence: string) => void
}) {
  const requestKey = `${workspaceId}|${competence.slice(0, 7)}|${refreshKey}`
  const requestVersion = useRef(0)
  const [state, setState] = useState<LoadState>({ kind: 'loading', requestKey })
  const current = state.requestKey === requestKey ? state : { kind: 'loading' as const, requestKey }

  useEffect(() => {
    const controller = new AbortController()
    const version = ++requestVersion.current
    const month = competence.slice(0, 7)
    const explicit = listBudgets(workspaceId, month, controller.signal).then(async (budgets) => {
      const budget = budgets.find((item) => !item.isArchived) ?? null
      return { budget, execution: budget ? await getBudgetExecution(workspaceId, budget.id, controller.signal) : null }
    })
    Promise.all([getBudgetSummary(workspaceId, month, controller.signal), explicit])
      .then(([summary, { budget, execution }]) => {
        if (version === requestVersion.current) setState({ kind: 'loaded', requestKey, summary, budget, execution })
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted && version === requestVersion.current) {
          setState({ kind: 'error', requestKey, message: errorMessage(error) })
        }
      })
    return () => controller.abort()
  }, [workspaceId, competence, refreshKey, requestKey])

  const total = current.kind === 'loaded' ? current.summary.total : null
  const defined = current.kind === 'loaded' && current.summary.state !== 'TargetNotDefined' && current.summary.state !== 'Unavailable' && total?.targetDefined === true
  return (
    <section className="calendar-budget" aria-labelledby="calendar-budget-title" aria-live="polite">
      <div className="calendar-budget__heading">
        <div>
          <h3 id="calendar-budget-title">Situação do orçamento</h3>
          <p className="meta">Todas as contas PF · {formatMonthYear(`${competence.slice(0, 7)}-01`)}</p>
          <p className="meta">Independente dos filtros da Agenda</p>
        </div>
        <button type="button" className="button--link" onClick={() => onNavigateToBudgets(competence.slice(0, 7))}>Ver orçamento completo</button>
      </div>
      {current.kind === 'loading' && <p className="status status--pending">Carregando situação do orçamento…</p>}
      {current.kind === 'error' && <p className="status status--down" role="status">Não foi possível carregar o orçamento: {current.message}</p>}
      {current.kind === 'loaded' && current.summary.state === 'Unavailable' && <p className="status status--down" role="status">Não foi possível apurar o orçamento desta competência.</p>}
      {current.kind === 'loaded' && current.summary.state !== 'Unavailable' && !defined && (
        <div className="calendar-budget__empty">
          <p>Nenhuma meta de gastos definida para esta competência.</p>
          <button type="button" onClick={() => onNavigateToBudgets(competence.slice(0, 7))}>Ir para Orçamentos</button>
        </div>
      )}
      {current.kind === 'loaded' && defined && total && (
        <>
          <CalendarBudgetTotals total={total} partial={current.summary.state === 'Partial'} />
          {current.budget && current.execution && <CalendarBudgetAlerts budget={current.budget} execution={current.execution} />}
        </>
      )}
    </section>
  )
}

function CalendarBudgetTotals({ total, partial }: { total: BudgetControlTotal; partial: boolean }) {
  // Mesmo total de "Orçamento PF do mês": realizado + comprometido + estimado contra a meta efetiva.
  const exceeded = total.status === 'Exceeded'
  const status: FinancialBudgetAlertStatus = exceeded ? 'Exceeded' : 'WithinBudget'
  return (
    <div className="calendar-budget__content">
      <div className={`calendar-budget__status calendar-budget__status--${status}`} role="status">
        <span aria-hidden="true">{statusIcons[status]}</span>
        <strong>{statusLabels[status]}</strong>
        {total.projectedPercent && <span>{total.projectedPercent.replace('.', ',')}% da meta{partial ? ' · cobertura parcial' : ''}</span>}
      </div>
      <dl className="calendar-budget__totals">
        <CalendarBudgetValue label="Meta" value={total.target ?? '0.00'} />
        <CalendarBudgetValue label="Consumo até hoje" value={total.realized} />
        <CalendarBudgetValue label="Comprometido" value={total.committed} />
        <CalendarBudgetValue label="Estimado" value={total.estimated} />
        <CalendarBudgetValue label="Consumo projetado" value={total.projected} />
        {exceeded ? <CalendarBudgetValue label="Excedente" value={total.excess ?? '0.00'} /> : <CalendarBudgetValue label="Disponível" value={total.margin ?? '0.00'} />}
      </dl>
    </div>
  )
}

function CalendarBudgetValue({ label, value }: { label: string; value: string }) {
  return <div><dt>{label}</dt><FinancialAmount as="dd" value={value} /></div>
}

function CalendarBudgetAlerts({ budget, execution }: { budget: FinancialBudget; execution: FinancialBudgetExecution }) {
  const targets = useMemo(() => execution.targets
    .filter((item) => item.groupingType === 'Category' && item.projectedStatus !== 'WithinBudget')
    .map((item) => ({
      item,
      name: (() => { const found = budget.targets.find((target) => target.id === item.targetId); return found?.category?.path ?? found?.category?.name ?? found?.name ?? 'Categoria' })(),
    }))
    .sort((a, b) => severity[a.item.projectedStatus] - severity[b.item.projectedStatus] || a.name.localeCompare(b.name, 'pt-BR')), [budget.targets, execution.targets])

  return (
    <section className="calendar-budget__alerts" aria-labelledby="calendar-budget-alerts-title">
      <h4 id="calendar-budget-alerts-title">Categorias que exigem atenção</h4>
      {targets.length === 0 ? <p className="meta">Nenhuma meta ativa exige atenção.</p> : (
        <ul>
          {targets.map(({ item, name }) => (
            <li key={item.targetId} className={`calendar-budget-alert calendar-budget-alert--${item.projectedStatus}`}>
              <div><strong>{name}</strong><span><span aria-hidden="true">{statusIcons[item.projectedStatus]}</span> {statusLabels[item.projectedStatus]}</span></div>
              <dl>
                <div><dt>Planejado</dt><dd>{formatBrlDecimal(item.planned)}</dd></div>
                <div><dt>Projetado</dt><dd>{formatBrlDecimal(item.projectedConsumption)}</dd></div>
                <div><dt>{item.projectedStatus === 'Exceeded' ? 'Excedente' : 'Disponível'}</dt><dd>{formatBrlDecimal(item.projectedStatus === 'Exceeded' ? item.exceededProjected : item.availableProjected)}</dd></div>
              </dl>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
import { FinancialAmount } from './FinancialAmount'
