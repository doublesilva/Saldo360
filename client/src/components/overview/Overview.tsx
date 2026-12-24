import { useCallback, useEffect, useMemo, useState } from 'react'
import type { GoalsTabKey } from '../../routing'
import { getPlanActual, type PlanActualDashboard, type PlanActualScopeChoice } from '../../api/planActual'
import { getDashboardOverview } from '../../api/overview'
import type { BudgetGroup } from '../budget/budgetText'
import type { ExpenseNature } from '../../api/expenseNature'
import { addCalendarMonths, todayInSaoPaulo } from '../../dates'
import { OverviewResult, OverviewComposition } from './OverviewResult'
import { OverviewBalanceCard } from './OverviewBalanceCard'
import { OverviewSummary, type PeriodKind } from './OverviewSummary'
import { OverviewBalanceTrend } from './OverviewBalanceTrend'
import { OverviewMovement } from './OverviewMovement'
import { OverviewBudgetSummary } from './OverviewBudgetSummary'
import { CoverageLine, SourceLine } from './OverviewProvenance'
import { OverviewBell } from './OverviewBell'
import { OverviewOverdraftOutlook } from './OverviewOverdraftOutlook'
import { OverviewToday } from './OverviewToday'
import { OverviewVerdict } from './OverviewVerdict'
import { OverviewQualityBadge } from './OverviewQualityBadge'
import { OverviewFinancialHealth } from './OverviewFinancialHealth'
import { OverviewMonthChanges } from './OverviewMonthChanges'
import { OverviewMonthlyCash } from './OverviewMonthlyCash'
import { OverviewReconciliation } from './OverviewReconciliation'
import { OverviewAlerts } from './OverviewAlerts'
import { OverviewEvolutionSection } from './OverviewEvolution'
import { OverviewBudgetProgress } from './OverviewBudgetProgress'
import { OverviewAccounts, OverviewGoals, OverviewRecent, OverviewUpcoming } from './OverviewLists'
import { OverviewSetupGuide } from './OverviewSetupGuide'
import { useSixMonthPlan } from './useSixMonthPlan'
import { useOverdraftOutlook } from './useOverdraftOutlook'
import { buildPriorityItems } from './priorityItems'
import { loadDecisionSummary } from '../decisionQueue/queueModel'
import { monthTitle, periodLabels, scopeLabel } from './overviewText'
import { useLoad } from './useLoad'
import { IndicatorItemsScope } from './IndicatorItems'
import { CompetenceInput } from '../CompetenceInput'
import { Icon } from '../Icon'
import { useMediaQuery } from '../../useMediaQuery'
import { useValuesHidden } from '../../privacy'
import '../../Overview.css'

// Visão móvel (V4/FINUX-35): no celular, o que se consulta todo dia vem primeiro; orçamento, evolução, contas e metas ficam recolhidos em seguida.
const compactMedia = '(max-width: 42rem)'

export type OverviewSection = 'accounts' | 'cards' | 'goals' | 'budgets' | 'calendar' | 'transactions' | 'transfers' | 'automation' | 'planning' | 'categories'
/** Contexto levado ao detalhe: o mês da Agenda, a competência do orçamento ou o recorte da lista de lançamentos. */
export interface OverviewNavigation { planningTab?: 'projection' | 'scenarios'; planningScope?: PlanActualScopeChoice; recoveryScope?: PlanActualScopeChoice; month?: string; calendarAccount?: string; competence?: string; budgetGroup?: BudgetGroup; transactions?: { from: string; to: string; accountId: string | null; expenseNature?: ExpenseNature; type?: 'Transfer' | 'Income' | 'Expense'; categoryId?: string }; newTransaction?: boolean; goalId?: string; goalsTab?: GoalsTabKey; automationTab?: 'connections' | 'automations' | 'decisions' | 'history'; connectionIds?: string[]; review?: { kind: 'nature' | 'category'; from?: string; to?: string } }

export interface OverviewSelection { competence: string; scope: PlanActualScopeChoice }

export type Go = (section: OverviewSection, context?: OverviewNavigation) => void
/** Estado de uma consulta para um bloco: dado pronto, carregando ou falha com nova tentativa. Nenhum bloco mostra dado de outra competência ou conta. */
export interface BlockLoad<T> { data: T | null; loading: boolean; error: unknown; retry: () => void }

/**
 * Visão Geral: cabeçalho com competência, conta e qualidade dos dados. Painel em quatro níveis: 1) saldo atual, saldo projetado e resultado; 2) evolução diária do saldo e recuperação do
 * cheque especial; 3) movimentação e orçamento PF; 4) próximas ações. Abaixo, orçamento mensal detalhado, evolução de seis meses e últimos lançamentos; e, na coluna de apoio, contas, próximos compromissos e metas. Cada seção carrega e falha de forma independente. Consultas: `plan-actual`, `financial-dashboard/overview` e `monthly-plan/six-months` (e, ao pedir "Ver todas", a distribuição
 * completa das despesas). Todo valor vem do servidor.
 */
export function Overview({ workspaceId, refreshKey = 0, selection, onSelectionChange, onNavigate, notice, onReady }: {
  /** A tela terminou as leituras principais (com ou sem falha): a rede está livre para adiantar o resto do site. */
  onReady?: () => void
  notice?: string | null
 
  workspaceId: string; refreshKey?: number; selection: OverviewSelection; onSelectionChange: (selection: OverviewSelection) => void; onNavigate: Go
}) {
  const { competence, scope } = selection
  const [projectionRevision, setProjectionRevision] = useState(0)
  const projectionKey = refreshKey + projectionRevision
  const key = `${workspaceId}|${competence}|${scope.kind}:${scope.accountId ?? ''}|${projectionKey}`

  const overview = useLoad(key, useCallback((signal: AbortSignal) => getDashboardOverview(workspaceId, competence, scope, signal), [workspaceId, competence, scope]))
  const data = overview.load.state === 'loaded' ? overview.load.data : null
  const needsSeparatePlan = overview.load.state === 'error' || (data !== null && data.planActual === undefined && data.quality === undefined)
  const plan = useLoad(key, useCallback((signal: AbortSignal) => getPlanActual(workspaceId, competence, scope, signal), [workspaceId, competence, scope]), needsSeparatePlan)

  // Fila "Requer sua decisão": mesma fonte da Central de Automação (somente leitura), recarregada junto com a tela depois de qualquer resolução.
  // Seis meses só depois da Visão Geral responder ou falhar: o que está no topo da tela chega primeiro, e a falha dela não esconde a evolução.
  const sixMonths = useSixMonthPlan(workspaceId, competence, scope, projectionKey, overview.load.state !== 'loading')
  const settled = overview.load.state !== 'loading' && sixMonths.load.state !== 'loading'
  useEffect(() => { if (settled) onReady?.() }, [settled, onReady])
  const queue = useLoad(key, useCallback((signal: AbortSignal) => loadDecisionSummary(workspaceId, signal), [workspaceId]))
  const queueData = queue.load.state === 'loaded' ? queue.load.data : null
  const planData = needsSeparatePlan ? (plan.load.state === 'loaded' ? plan.load.data : null) : data?.planActual ?? null
  const reconciliation = data?.quality?.blocks.reconciliation
  const planBlock: BlockLoad<PlanActualDashboard> = { data: planData, loading: needsSeparatePlan ? plan.load.state === 'loading' : overview.load.state === 'loading', error: needsSeparatePlan && plan.load.state === 'error' ? plan.load.error : null, retry: needsSeparatePlan ? plan.retry : overview.retry }
  const overviewBlock = { loading: overview.load.state === 'loading', error: overview.load.state === 'error' ? overview.load.error : null, retry: overview.retry }
  // A API é a fonte da verdade do escopo: guarda-se a última lista de contas para o seletor não esvaziar durante a recarga.
  const choices = planData?.scope ?? overview.previous?.planActual?.scope ?? plan.previous?.scope ?? null
  const reloadAll = () => { if (needsSeparatePlan) plan.retry(); overview.retry(); queue.retry(); sixMonths.retry() }

  const scopeText = data
    ? data.scopeKind === 'all' || !data.scopeAccountId ? 'Todas as contas'
      : `${data.scopeKind === 'primary' ? 'Conta principal · ' : ''}${data.accounts.items.find(a => a.accountId === data.scopeAccountId)?.name ?? 'Conta'}`
    : planData ? scopeLabel(planData.scope) : ''
  const hidden = useValuesHidden()
  const items = useMemo(() => buildPriorityItems({ competence, decision: data?.decision ?? null, control: data?.budgetControl ?? null, pfControl: data?.pfBudgetControl ?? null, plan: planData, classification: data?.classification ?? null, decisions: queueData }),
    // Os textos trazem valores já formatados: precisam ser refeitos quando "Ocultar valores" muda.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [competence, data, planData, queueData, hidden])
  const alertsState = { loading: planBlock.loading || overviewBlock.loading || queue.load.state === 'loading', failed: Boolean(planBlock.error || overviewBlock.error || queue.load.state === 'error' || queueData?.failedSources.length) }
  // Enquanto o servidor não responde, o mês já é reconhecido pela competência: os títulos não piscam com os do mês corrente.
  const currentMonth = todayInSaoPaulo().slice(0, 7)
  const kind: PeriodKind = data?.monthlyResult?.periodKind ?? planData?.periodKind ?? (competence > currentMonth ? 'Future' : competence < currentMonth ? 'Past' : 'Current')
  const outlookLoad = useOverdraftOutlook(workspaceId, competence, planData?.periodKind === 'Current' ? data?.scopeAccountId ?? null : null, projectionKey)
  // Reserva o lugar da recuperação enquanto a conta do recorte ainda não é conhecida: o painel não muda de forma ao carregar.
  const outlook = overviewBlock.loading && kind === 'Current' && scope.kind !== 'all' ? { state: 'loading' as const } : outlookLoad
  const overdraftAlert = items.find(item => item.key === 'overdraft-used')
  const coveredKey = outlook.state === 'ready' && overdraftAlert?.accountId && overdraftAlert.accountId === data?.scopeAccountId ? overdraftAlert.key : null
  const compact = useMediaQuery(compactMedia)
  // FINUX-54: o veredito fica no topo (no celular, dentro do "Hoje"). Mês encerrado não tem cobertura a avaliar; os números dele continuam na Saúde financeira.
  const verdictOnTop = compact || kind !== 'Past'
  // Avisos já respondidos por outro bloco da página: o excesso total está no orçamento; a cobertura, na Situação do mês; o cheque especial em uso, na recuperação.
  const covered = ['total-over', ...(compact ? [] : ['coverage']), ...(coveredKey ? [coveredKey] : [])]
  const [contextOpen, setContextOpen] = useState(false)
  const [bellOpen, setBellOpen] = useState(false)
  const [healthOpened, setHealthOpened] = useState(false)
  const [qualityOpen, setQualityOpen] = useState(false)
  const openAutomation = (connectionIds: string[]) => onNavigate('automation', { automationTab: 'connections', connectionIds })
  const setCompetence = (value: string) => { if (/^\d{4}-\d{2}$/.test(value)) onSelectionChange({ competence: value, scope }) }
  const step = (months: number) => setCompetence(addCalendarMonths(`${competence}-01`, months).slice(0, 7))
  const recentRange = data ? { from: data.recent.from, to: data.recent.through, accountId: data.scopeAccountId } : null
  const monthlyCashProps = { competence, plan: sixMonths, workspaceId, scope, refreshKey: projectionKey, onNavigate, onDiscarded: () => setProjectionRevision(revision => revision + 1) }

  const budget = <div className="ov-budget-area">
    <OverviewBudgetProgress key={projectionKey} control={data?.pfBudgetControl ?? null} fixedTarget={data?.budget.state === 'Complete' ? data.budget.fixed?.planned ?? null : null}
      scopeLabel="Todas as contas PF" queriedAt={overview.loadedAt} monthLabel={monthTitle(competence)} workspaceId={workspaceId} competence={competence} {...overviewBlock}
      onOpenBudget={() => onNavigate('budgets', { competence })} onOpenCards={() => onNavigate('cards')} />
  </div>
  const evolution = <OverviewEvolutionSection competence={competence} plan={sixMonths} />
  const recent = <OverviewRecent recent={data?.recent ?? null} {...overviewBlock} workspaceId={workspaceId} onClassified={reloadAll}
    onOpenAll={() => recentRange && onNavigate('transactions', { transactions: recentRange, newTransaction: data?.recent.items.length === 0 })} />
  const accounts = <OverviewAccounts accounts={data?.accounts ?? null} {...overviewBlock} onOpen={() => onNavigate('accounts')} />
  const upcoming = <OverviewUpcoming commitments={data?.commitments ?? null} {...overviewBlock}
    onOpenAgenda={month => onNavigate('calendar', { month: month ?? competence })} onOpenCards={() => onNavigate('cards')} />
  const hasGoals = Boolean(data && data.goals.state === 'Complete' && data.goals.activeCount > 0)
  const goals = hasGoals && data ? <OverviewGoals goals={data.goals} onOpen={() => onNavigate('goals')} onOpenGoal={goalId => onNavigate('goals', { goalId })} /> : null

  const contextFields = <>
    <div className="ov-month" role="group" aria-label="Competência analisada">
      <button type="button" className="ov-icon-button" aria-label="Mês anterior" onClick={() => step(-1)}>‹</button>
      <CompetenceInput value={competence} onChange={setCompetence} />
      <button type="button" className="ov-icon-button" aria-label="Próximo mês" onClick={() => step(1)}>›</button>
    </div>
    <select aria-label="Conta ou consolidado" value={scope.kind === 'account' ? `account:${scope.accountId}` : scope.kind} onChange={event => {
      const next = event.target.value
      onSelectionChange({ competence, scope: next.startsWith('account:') ? { kind: 'account', accountId: next.slice('account:'.length) } : { kind: next as 'primary' | 'all' } })
    }}>
      <option value="primary">{choices?.primaryAccountName ? `Conta principal · ${choices.primaryAccountName}` : 'Conta principal'}</option>
      <option value="all">Todas as contas (consolidado)</option>
      {(choices?.accounts ?? []).map(account => <option key={account.accountId} value={`account:${account.accountId}`}>{account.name} · {account.scope}{account.isActive ? '' : ' (inativa)'}</option>)}
    </select>
  </>
  const bell = <OverviewBell items={items} state={alertsState} open={bellOpen} onOpenChange={setBellOpen} onNavigate={onNavigate} onReload={reloadAll} />
  const actions = <OverviewAlerts items={items} covered={covered} state={alertsState} onNavigate={onNavigate} onReload={reloadAll} onOpenAll={() => setBellOpen(true)} />
  const setupGuide = <OverviewSetupGuide workspaceId={workspaceId} competence={competence} scope={scope} refreshKey={refreshKey} plan={sixMonths} pfBudget={{ loading: overviewBlock.loading, control: data?.pfBudgetControl ?? null }} onNavigate={onNavigate} />
  const changes = kind === 'Future' ? null : <OverviewMonthChanges workspaceId={workspaceId} competence={competence} scope={scope} accountId={data?.scopeAccountId ?? null} refreshKey={projectionKey}
    ready={overview.load.state !== 'loading'} compact={compact} onNavigate={onNavigate} />
  const newEntry = () => onNavigate('transactions', { newTransaction: true })

  return <IndicatorItemsScope workspaceId={workspaceId} competence={competence} scope={scope} consolidated={data?.scopeKind === 'all'}><div className="ov">
    {/* Um aviso curto ao terminar de carregar: a página inteira como região viva faria o leitor de tela repetir tudo a cada mudança. */}
    <p className="visually-hidden" role="status">{data && !overviewBlock.loading && !planBlock.loading ? `${monthTitle(competence)} carregado.` : ''}</p>
    <header className="ov-header">
      {/* Celular: mês e conta, sino e novo lançamento em uma linha; os campos abrem ao tocar no mês. */}
      {compact && <div className="ov-context">
        <h2><button type="button" className="ov-context__toggle" aria-expanded={contextOpen} aria-controls="ov-context-fields" onClick={() => setContextOpen(open => !open)}>
          <span className="ov-context__month">{monthTitle(competence)}<Icon name="chevron" /></span>
          <span className="ov-meta">{scopeText || 'Carregando conta…'}{planData && planData.periodKind !== 'Current' ? ` · ${periodLabels[planData.periodKind]}` : ''}</span>
          <span className="visually-hidden">Alterar mês e conta</span>
        </button></h2>
        {bell}
        <button type="button" className="button--primary ov-context__new" aria-label="Novo lançamento" onClick={newEntry}><Icon name="plus" /></button>
        {contextOpen && <div id="ov-context-fields" className="ov-filters">{contextFields}</div>}
      </div>}
      <div className="ov-header__title">
        {!compact && <>
          <h2>{monthTitle(competence)}{planData && <span className="ov-period">{periodLabels[planData.periodKind]}</span>}</h2>
          <p className="ov-meta">{scopeText || 'Carregando conta…'}</p>
        </>}
        {notice && <p className="ov-meta" role="status">{notice}</p>}
        <OverviewQualityBadge quality={data?.quality} plan={planData} loading={overviewBlock.loading || planBlock.loading} short={compact} source={data?.decision?.context.source} open={qualityOpen} onOpenChange={setQualityOpen} workspaceId={workspaceId} onSynced={reloadAll} onOpenAutomation={openAutomation}
          origin={data && <>
            {!data.quality && <CoverageLine partial={data.monthlyResult?.state === 'Partial' || planData?.coverage.complete === false} reasons={[...(data.monthlyResult?.reasons ?? []), ...(planData?.coverage.reasons ?? [])]} />}
            {planData && planData.situation.unavailableAccounts > 0 && <p className="ov-meta">{planData.situation.unavailableAccounts === 1 ? 'Uma conta ficou' : `${planData.situation.unavailableAccounts} contas ficaram`} fora do saldo projetado.</p>}
            <SourceLine source={data.decision?.context.source} updatedAt={data.decision?.context.lastSyncedAt} queriedAt={overview.loadedAt} />
          </>} />
      </div>
      {!compact && <div className="ov-filters">
        {contextFields}
        {bell}
        <button type="button" className="button--primary ov-new" onClick={newEntry}>+ Novo lançamento</button>
      </div>}
    </header>

    {/* FINUX-35: no celular a análise do mês abre por padrão; o "Hoje" fica recolhido em uma linha com o veredito, e as ações vêm logo após o resumo. */}
    {compact && <OverviewToday data={data} loading={overviewBlock.loading} outlook={outlook} competence={competence} onNavigate={onNavigate} />}
    {!compact && verdictOnTop && <OverviewVerdict data={data} loading={overviewBlock.loading} competence={competence} onNavigate={onNavigate} />}
    <div className="ov-dashboard-lead">
      <OverviewSummary competence={competence} kind={kind} result={data?.monthlyResult ?? null} decision={data?.decision ?? null} plan={planData} planLoading={planBlock.loading} block={overviewBlock} />
      {compact && actions}
      <OverviewBalanceTrend workspaceId={workspaceId} competence={competence} accountId={data?.scopeAccountId ?? null} refreshKey={projectionKey} decision={data?.decision ?? null} block={overviewBlock} wide={outlook.state === 'none'}
        minimumAbove={!compact && verdictOnTop && Boolean(data?.scopeAccountId)} />
      <OverviewOverdraftOutlook load={outlook} onOpen={() => data?.scopeAccountId && onNavigate('planning', { planningTab: 'projection', competence, recoveryScope: { kind: 'account', accountId: data.scopeAccountId } })}
        onPlan={() => data?.scopeAccountId && onNavigate('planning', { planningTab: 'scenarios', competence, planningScope: { kind: 'account', accountId: data.scopeAccountId } })} />
      <OverviewMovement data={data} loading={overviewBlock.loading} competence={competence} kind={kind} />
      {compact && <OverviewBudgetSummary control={data?.pfBudgetControl ?? null} loading={overviewBlock.loading} onOpen={() => onNavigate('budgets', { competence })} />}
      {!compact && actions}
    </div>
    {changes}
    {setupGuide}
    {compact ? <div className="ov-grid ov-grid--compact">
      {upcoming}
      {recent}
      <details className="ov-details ov-more"><summary>Orçamento e evolução</summary><div className="ov-grid">{budget}{evolution}</div></details>
      <details className="ov-details ov-more"><summary>Contas{hasGoals ? ' e metas' : ''}</summary><div className="ov-grid">{accounts}{goals}</div></details>
    </div> : <div className="ov-grid">
      <div className="ov-grid__main">
        {budget}
        {evolution}
        {recent}
      </div>
      <aside className="ov-grid__side" aria-label="Contas, compromissos e objetivos">
        {accounts}
        {upcoming}
        {goals}
      </aside>
    </div>}

    {/* Nível "Investigar" (diretriz, princípio 4): conferências detalhadas ficam no fim, recolhidas; o selo do cabeçalho resume a qualidade dos dados. */}
    <section className="ov-investigate" aria-labelledby="ov-investigate-title">
      <h3 id="ov-investigate-title">Investigar</h3>
      {data && <details className="ov-details ov-more" onToggle={event => { if (event.currentTarget.open) setHealthOpened(true) }}><summary>Saúde financeira e disponibilidade</summary><OverviewFinancialHealth workspaceId={workspaceId} opened={healthOpened} data={data} shownAbove={verdictOnTop} onNavigate={onNavigate} /></details>}
      <details className="ov-details ov-more"><summary>Consultar fluxo de caixa PF e PJ</summary><OverviewMonthlyCash {...monthlyCashProps} /></details>

      <details className="ov-details ov-more">
        <summary>Conciliação do caixa{reconciliation?.state === 'Partial' ? reconciliation.reasons.includes('BankDifferenceExplainedByPending') ? ' · Diferença explicada' : ' · Divergência' : reconciliation?.state === 'Unavailable' ? ' · Indisponível' : ''}</summary>
      <OverviewReconciliation reconciliation={data?.cashFlow?.reconciliation} />
      <div className="ov-top">
        <div className="ov-top__result"><OverviewResult competence={competence} result={data?.monthlyResult ?? null} decision={data?.decision ?? null} plan={planData} block={overviewBlock} /></div>
        <div className="ov-top__composition"><OverviewComposition workspaceId={workspaceId} scope={scope} competence={competence} result={data?.monthlyResult ?? null} scopeAccountId={data?.scopeAccountId ?? null}
          consolidated={(data?.scopeKind ?? scope.kind) === 'all'} block={overviewBlock} onNavigate={onNavigate} /></div>
        <div className="ov-top__balance"><OverviewBalanceCard plan={planBlock} decision={data?.decision ?? null} limit={data?.monthlyResult?.overdraft ?? null} overview={overviewBlock} onNavigate={onNavigate} /></div>
      </div>
      </details>
    </section>
  </div></IndicatorItemsScope>
}
