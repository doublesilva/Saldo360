import { useEffect, useRef, useState, type ReactNode } from 'react'
import { AppShell } from './AppShell'
import '../screenStyles' // antes das telas: define a ordem do CSS
import { todayInSaoPaulo } from '../dates'
import { useValuesHidden } from '../privacy'
import { listAccounts } from '../api/accounts'
import { accountFromParams, accountToParam, goalsTabFromParams, goalsTabParams, type GoalsTabKey, isCommitmentSection, isCompetence, parseRoute, planningTabFromParams, planningTabParams, problemNotice, routeUrl, sectionPaths, settingsTabFromParams, settingsTabParams, type SettingsTabKey, unavailableAccountNotice, type AppRoute, type PlanningTabKey, type RouteSection } from '../routing'
import type { CategoryType } from '../api/categories'
import type { EntriesFilters } from '../api/financialEntries'
import type { PlanActualScopeChoice } from '../api/planActual'
import { ensurePersonal, type PersonalWorkspace } from '../api/workspaces'
import type { BudgetGroup } from './budget/budgetText'
import { Overview, type OverviewNavigation, type OverviewSection, type OverviewSelection } from './overview/Overview'
import type { CalendarFilters } from './FinancialCalendar'
import type { PlanningState } from './PlanningHub'
import type { AutomationEntry } from './AutomationCenter'
import { Accounts, AutomationCenter, Categories, FinancialBudgetsPage, FinancialCalendarPage, FinancialCreditCardsPage, FinancialDebts, FinancialRecurrences, GoalsHub, Planned, PlanningHub, preloadScreens, Transactions, Transfers, WorkspaceSettings } from './screens'
import { ScreenBoundary } from './ScreenBoundary'
import { Commitments } from './Commitments'
import { SettingsNavigation } from './SettingsLink'
import { isPluggyLabAvailable } from '../api/pluggyPoc'
import type { ResetResult } from '../api/financialReset'

export function PersonalFinance({ userArea }: { userArea?: ReactNode }) {
  const [workspace, setWorkspace] = useState<PersonalWorkspace | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [retry, setRetry] = useState(0)
  const [resetResult, setResetResult] = useState<ResetResult | null>(null)
  const [generation, setGeneration] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    ensurePersonal(controller.signal).then(result => { if (!controller.signal.aborted) setWorkspace(result) })
      .catch((cause: unknown) => { if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : 'Falha ao abrir orçamento.') })
    return () => controller.abort()
  }, [retry])
  if (workspace) return <>{resetResult && <div role="status" className="workspace-reset-result"><p>Orçamento reiniciado. Todos os dados financeiros deste orçamento foram removidos. Sua conta continua ativa. As categorias e subcategorias padrão foram recriadas do zero. Para voltar a usar o banco, reconecte-o: as conexões e os dados importados da Pluggy foram apagados.</p>
    {error && <p role="alert">{error}</p>}</div>}
    <WorkspaceArea key={`${workspace.id}:${generation}`} workspace={workspace} userArea={userArea} onReset={value => { window.history.replaceState(null, '', '/'); setResetResult(value); setGeneration(old => old + 1) }} /></>
  return <div className="bootstrap-state"><div className="bootstrap-state__user">{userArea}</div><section className="card">{error ? <><p role="alert">{error}</p><button type="button" onClick={() => { setError(null); setRetry(value => value + 1) }}>Tentar novamente</button></> : <p role="status">Abrindo seu orçamento pessoal…</p>}</section></div>
}

const scopeParam = (scope: PlanActualScopeChoice) => accountToParam(scope.kind === 'all' ? { kind: 'all' } : scope.kind === 'account' && scope.accountId ? { kind: 'account', accountId: scope.accountId } : { kind: 'default' })

function overviewParams(selection: OverviewSelection) {
  const params = new URLSearchParams({ competencia: selection.competence })
  const account = scopeParam(selection.scope)
  if (account) params.set('conta', account)
  return params
}

function selectionFromParams(params: URLSearchParams): OverviewSelection {
  const competence = params.get('competencia')
  const account = accountFromParams(params)
  return {
    competence: isCompetence(competence) ? competence : todayInSaoPaulo().slice(0, 7),
    scope: account.kind === 'all' ? { kind: 'all' } : account.kind === 'account' ? { kind: 'account', accountId: account.accountId } : { kind: 'primary' },
  }
}

function isSection(value: string): value is RouteSection { return value in sectionPaths }
function isPlanningTab(value: string): value is PlanningTabKey { return value in planningTabParams }

function WorkspaceArea({ workspace, onReset, userArea }: { workspace: PersonalWorkspace; onReset: (result: ResetResult) => void; userArea?: ReactNode }) {
  // A seção e os filtros essenciais vivem na URL: recarregar, voltar, avançar e abrir um link restauram a tela. Sem biblioteca de rotas.
  const [route, setRoute] = useState<AppRoute>(() => parseRoute(window.location))
  const [routeKey, setRouteKey] = useState(0)
  const [notice, setNotice] = useState<string | null>(() => route.problems.length ? problemNotice : null)
  // Contas já confirmadas para os parâmetros da URL (as escolhidas nas próprias telas entram direto).
  const [validAccounts, setValidAccounts] = useState<ReadonlySet<string>>(() => new Set())
  const knownAccounts = useRef<ReadonlySet<string> | null>(null)
  const section = route.section
  const [version, setVersion] = useState(0)
  const [competence, setCompetence] = useState<string | undefined>()
  const [budgetGroup, setBudgetGroup] = useState<BudgetGroup | undefined>()
  // Competência e conta da Visão Geral ficam aqui para sobreviver à ida a um detalhe e à volta.
  const [overviewSelection, setOverviewSelection] = useState<OverviewSelection>(() => route.section === 'overview' ? selectionFromParams(route.params) : { competence: todayInSaoPaulo().slice(0, 7), scope: { kind: 'primary' } })
  const [transactionContext, setTransactionContext] = useState<{ key: number; filters?: OverviewNavigation['transactions']; newTransaction?: boolean } | null>(null)
  const changed = () => setVersion(value => value + 1)
  const workspaceId = workspace.id
  // Redesenha a seção aberta (sem remontar: filtros e formulários ficam) quando o usuário oculta ou mostra os valores.
  useValuesHidden()

  const current = () => window.location.pathname + window.location.search
  const go = (target: RouteSection, params?: URLSearchParams, mode: 'push' | 'replace' = 'push') => {
    const url = routeUrl(target, params)
    const changedUrl = url !== current()
    if (changedUrl) window.history[mode === 'push' ? 'pushState' : 'replaceState'](null, '', url)
    const account = params?.get('conta')
    if (account && account !== 'todas') setValidAccounts(known => known.has(account) ? known : new Set(known).add(account))
    if (changedUrl) {
      const next = parseRoute(window.location)
      setRoute(next)
      if (mode === 'push') setNotice(null)
    }
  }

  // Normaliza uma URL aberta com caminho ou parâmetros inválidos (substitui a entrada: não cria histórico). Lê o endereço de agora: a tela aberta pode já tê-lo corrigido.
  useEffect(() => {
    const opened = parseRoute(window.location)
    if (opened.problems.length || opened.legacy) window.history.replaceState(null, '', routeUrl(opened.section, opened.params))
  }, [])
  useEffect(() => {
    const onPop = () => {
      const next = parseRoute(window.location)
      if (next.problems.length || next.legacy) window.history.replaceState(null, '', routeUrl(next.section, next.params))
      if (next.section === 'overview') setOverviewSelection(selectionFromParams(next.params))
      setRoute(next); setRouteKey(key => key + 1); setNotice(next.problems.length ? problemNotice : null)
    }
    window.addEventListener('popstate', onPop)
    return () => window.removeEventListener('popstate', onPop)
  }, [])

  // Conta da URL (link colado, recarga, histórico): só vale se existir neste orçamento; senão cai no padrão do módulo, avisando no bloco de filtros.
  const urlAccount = accountFromParams(route.params)
  const accountToCheck = urlAccount.kind === 'account' && (section === 'overview' || section === 'transactions' || section === 'calendar' || section === 'planning') ? urlAccount.accountId : null
  const awaitingAccount = accountToCheck !== null && !validAccounts.has(accountToCheck)
  useEffect(() => {
    if (!accountToCheck || validAccounts.has(accountToCheck)) return
    const controller = new AbortController()
    const settle = (ids: ReadonlySet<string> | null) => {
      if (controller.signal.aborted) return
      if (ids === null || ids.has(accountToCheck)) { setValidAccounts(known => new Set(known).add(accountToCheck)); return }
      const params = new URLSearchParams(window.location.search); params.delete('conta')
      window.history.replaceState(null, '', routeUrl(parseRoute(window.location).section, params))
      const next = parseRoute(window.location)
      if (next.section === 'overview') setOverviewSelection(selectionFromParams(next.params))
      setRoute(next); setRouteKey(key => key + 1); setNotice(unavailableAccountNotice)
    }
    if (knownAccounts.current) settle(knownAccounts.current)
    else listAccounts(workspaceId, true, controller.signal)
      .then(accounts => { knownAccounts.current = new Set(accounts.map(account => account.id.toLowerCase())); settle(knownAccounts.current) })
      .catch(() => settle(null)) // sem lista, a própria tela mostra o erro da API
    return () => controller.abort()
  }, [accountToCheck, validAccounts, workspaceId])

  const selectOverview = (selection: OverviewSelection) => { setOverviewSelection(selection); go('overview', overviewParams(selection)) }
  const navigate = (target: string) => {
    // Abas do Planejamento pelo menu ("planning:projection"): mantém competência e conta e reabre a tela na aba pedida.
    const tab = target.startsWith('planning:') ? target.slice('planning:'.length) : null
    if (tab !== null) {
      if (!isPlanningTab(tab) || (section === 'planning' && (planningTabFromParams(route.params) ?? 'monthly') === tab)) return
      const params = new URLSearchParams({ aba: planningTabParams[tab] })
      for (const name of ['competencia', 'conta'] as const) { const value = section === 'planning' ? route.params.get(name) : null; if (value) params.set(name, value) }
      go('planning', params)
      setRouteKey(key => key + 1)
      return
    }
    if (!isSection(target) || target === section) return
    go(target, target === 'overview' ? overviewParams(overviewSelection) : undefined)
  }
  const openSettings = (tab: SettingsTabKey, month?: string) => go('settings', new URLSearchParams({ aba: settingsTabParams[tab], ...(month ? { competencia: month } : {}) }))
  const agenda = (value: string) => go('calendar', new URLSearchParams({ competencia: value }))
  const budgets = (value: string) => { setCompetence(value); setBudgetGroup(undefined); go('budgets') }
  // Orçamento → central de automação: abre a lista de revisão com as despesas do período sem tipo definido, inclusive as compras de cartão importadas.
  const [goalId, setGoalId] = useState<string | undefined>()
  const [automationEntry, setAutomationEntry] = useState<AutomationEntry | undefined>()
  const reviewClassification = (range: { from: string; to: string }) => { setAutomationEntry({ key: Date.now(), tab: 'automations', review: { kind: 'nature', ...range } }); go('automation') }
  const goalsParams = (tab: GoalsTabKey) => tab === 'netWorth' ? new URLSearchParams({ aba: goalsTabParams[tab] }) : undefined
  const selectGoalsTab = (tab: GoalsTabKey) => go('goals', goalsParams(tab))
  // Resumo → detalhe: leva a conta, a competência ou a data da Visão Geral para a página de destino.
  const openFromOverview = (target: OverviewSection, context?: OverviewNavigation) => {
    setCompetence(target === 'budgets' ? context?.competence : undefined)
    setBudgetGroup(target === 'budgets' ? context?.budgetGroup : undefined)
    setTransactionContext(target === 'transactions' ? { key: Date.now(), filters: context?.transactions, newTransaction: context?.newTransaction } : null)
    setGoalId(target === 'goals' ? context?.goalId : undefined)
    if (target === 'automation') setAutomationEntry({ key: Date.now(), tab: context?.automationTab, review: context?.review, connectionIds: context?.connectionIds })
    let params: URLSearchParams | undefined
    if (target === 'calendar' && context?.month) params = new URLSearchParams({ competencia: context.month })
    if (target === 'calendar' && context?.calendarAccount) {
      params ??= new URLSearchParams()
      params.set('conta', context.calendarAccount)
    }
    if (target === 'transactions' && context?.transactions) {
      params = new URLSearchParams()
      if (context.transactions.from) params.set('competencia', context.transactions.from.slice(0, 7))
      if (context.transactions.accountId) params.set('conta', context.transactions.accountId)
      if (context.transactions.type) params.set('tipo', context.transactions.type)
      else if (context.transactions.expenseNature) params.set('tipo', 'Expense')
    }
    if (target === 'goals' && context?.goalsTab) params = goalsParams(context.goalsTab)
    if (target === 'planning') {
      params = new URLSearchParams({ aba: planningTabParams[context?.planningTab ?? 'monthly'] })
      if (context?.competence) params.set('competencia', context.competence)
      if (context?.planningScope) { const account = scopeParam(context.planningScope); if (account) params.set('conta', account) }
      if (context?.recoveryScope) { const account = scopeParam(context.recoveryScope); if (account) params.set('conta', account); if (context.recoveryScope.kind === 'account') params.set('recuperacao', '1') }
    }
    go(target, params)
  }
  const reportCalendar = (filters: CalendarFilters, mode: 'push' | 'replace') => {
    const params = new URLSearchParams({ competencia: filters.month })
    if (filters.account) params.set('conta', filters.account)
    if (filters.type) params.set('tipo', filters.type)
    go('calendar', params, mode)
  }
  const reportPlanning = (state: PlanningState, mode: 'push' | 'replace') => {
    const params = new URLSearchParams({ aba: planningTabParams[state.tab], competencia: state.competence })
    const account = scopeParam(state.scope)
    if (account) params.set('conta', account)
    if (state.recovery) params.set('recuperacao', '1')
    go('planning', params, mode)
  }
  const reportTransactions = (filters: { competence: string; accountId: string; type: string }) => {
    const params = new URLSearchParams({ competencia: filters.competence })
    if (filters.accountId) params.set('conta', filters.accountId)
    if (filters.type) params.set('tipo', filters.type)
    go('transactions', params)
  }
  // Central de automação: só aparece quando a API habilita a Pluggy para este usuário (Pluggy:Enabled).
  const [pluggyLab, setPluggyLab] = useState(false)
  const [labChecked, setLabChecked] = useState(false)
  useEffect(() => {
    const controller = new AbortController()
    isPluggyLabAvailable(workspaceId, controller.signal).then(available => { if (!controller.signal.aborted) { setPluggyLab(available); setLabChecked(true) } }).catch(() => undefined)
    return () => controller.abort()
  }, [workspaceId])
  useEffect(() => { if (labChecked && !pluggyLab && section === 'automation') go('overview', overviewParams(overviewSelection), 'replace') })

  const calendarAccount = urlAccount.kind === 'all' ? 'todas' : urlAccount.kind === 'account' ? urlAccount.accountId : undefined
  const calendarType = route.params.get('tipo') as CategoryType | null
  const planningAccount: PlanActualScopeChoice | undefined = urlAccount.kind === 'all' ? { kind: 'all' } : urlAccount.kind === 'account' ? { kind: 'account', accountId: urlAccount.accountId } : undefined
  const planningTab = planningTabFromParams(route.params)
  const transactionInitial = {
    ...(transactionContext?.filters ? {
      to: transactionContext.filters.to,
      ...(transactionContext.filters.expenseNature ? { expenseNature: transactionContext.filters.expenseNature } : {}),
      ...(transactionContext.filters.categoryId ? { categoryId: transactionContext.filters.categoryId } : {}),
    } : {}),
    from: `${route.params.get('competencia') ?? todayInSaoPaulo().slice(0, 7)}-01`,
    accountId: urlAccount.kind === 'account' ? urlAccount.accountId : '',
    type: (route.params.get('tipo') ?? undefined) as EntriesFilters['type'],
  }
  const waiting = <section className="card" role="status">Conferindo a conta do link…</section>
  // As abas de Compromissos ficam fora da tela que remonta a cada seção: trocar de aba pelo teclado não perde o foco.
  const commitmentTabs = (screen: ReactNode) => isCommitmentSection(section) ? <Commitments section={section} onSelect={target => go(target)}>{screen}</Commitments> : screen
  return <SettingsNavigation.Provider value={openSettings}><AppShell section={section} planningTab={planningTab} onNavigate={navigate} automation={pluggyLab} workspaceName={workspace.name} userArea={userArea}>{commitmentTabs(<ScreenBoundary key={section}>
    {section === 'automation' && pluggyLab && <AutomationCenter key={automationEntry?.key} workspaceId={workspaceId} refreshKey={String(version)} onChanged={changed} entry={automationEntry} />}
    {section === 'settings' && <WorkspaceSettings workspaceId={workspaceId} tab={settingsTabFromParams(route.params)} competence={route.params.get('competencia') ?? todayInSaoPaulo().slice(0, 7)} onSelect={openSettings}
      onNavigate={target => go(target)} automation={pluggyLab} onChanged={changed} onReset={onReset} />}
    {section === 'overview' && (awaitingAccount ? waiting : <Overview workspaceId={workspaceId} refreshKey={version} selection={overviewSelection} onSelectionChange={selectOverview} onNavigate={openFromOverview} notice={notice} onReady={preloadScreens} />)}
    {section === 'calendar' && (awaitingAccount ? waiting : <FinancialCalendarPage key={routeKey} workspaceId={workspaceId} initialMonth={route.params.get('competencia') ? `${route.params.get('competencia')}-01` : undefined} initialAccount={calendarAccount} initialType={calendarType ?? undefined}
      filterNotice={notice} onFiltersChange={reportCalendar} onChanged={changed} onNavigateToBudgets={budgets} onNavigateToCards={() => go('cards')} onNavigateToProjection={account => go('planning', new URLSearchParams({ aba: planningTabParams.projection, conta: account }))} />)}
    {section === 'budgets' && <FinancialBudgetsPage key={`${competence}:${budgetGroup}`} workspaceId={workspaceId} initialCompetence={competence} initialGroup={budgetGroup} refreshKey={version} onNavigateToAgenda={agenda} onReviewClassification={reviewClassification} />}
    {section === 'cards' && <FinancialCreditCardsPage workspaceId={workspaceId} refreshKey={version} onChanged={changed} />}
    {section === 'recurrences' && <FinancialRecurrences workspaceId={workspaceId} refreshKey={version} onChanged={changed} onNavigateToAgenda={agenda} />}
    {section === 'planning' && (awaitingAccount ? waiting : <PlanningHub key={routeKey} initialTab={planningTab} initialCompetence={route.params.get('competencia') ?? undefined} initialScope={planningAccount}
      recoveryScope={route.params.get('recuperacao') && planningAccount?.kind === 'account' ? planningAccount : undefined} notice={notice} onStateChange={reportPlanning} onNavigateToBudgets={budgets} onNavigateToAgenda={(month, account) => go('calendar', new URLSearchParams({ competencia: month, conta: account }))} workspaceId={workspaceId} refreshKey={version} onChanged={changed} />)}
    {section === 'debts' && <FinancialDebts workspaceId={workspaceId} refreshKey={version} onChanged={changed} />}
    {section === 'goals' && <GoalsHub tab={goalsTabFromParams(route.params)} onSelectTab={selectGoalsTab} onRegisterDebt={() => go('debts')} initialGoalId={goalId} workspaceId={workspaceId} refreshKey={version} onChanged={changed} onNavigateToPlanning={() => go('planning')} onChooseEssentials={() => go('categories')} />}
    {section === 'accounts' && <Accounts workspaceId={workspaceId} members={[{ userId: workspace.ownerUserId, displayName: 'Você', isCurrentUser: true }]} balanceVersion={version} onOpenStatement={(filters) => { setTransactionContext({ key: Date.now(), filters: { from: filters.from, to: filters.to, accountId: filters.accountId, type: filters.type } }); const params = new URLSearchParams({ competencia: filters.from.slice(0, 7), conta: filters.accountId, tipo: filters.type }); go('transactions', params) }} />}
    {section === 'categories' && <Categories workspaceId={workspaceId} />}
    {section === 'transactions' && (awaitingAccount ? waiting : <Transactions key={`${routeKey}:${transactionContext?.key ?? ''}`} workspaceId={workspaceId} onChanged={changed} refreshKey={version} initialFilters={transactionInitial} startWithForm={transactionContext?.newTransaction} onNavigate={navigate} onFiltersChange={reportTransactions} />)}
    {section === 'transfers' && <Transfers workspaceId={workspaceId} onChanged={changed} />}
    {section === 'planned' && <Planned workspaceId={workspaceId} onChanged={changed} refreshKey={version} />}
  </ScreenBoundary>)}</AppShell></SettingsNavigation.Provider>
}
