import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { MonthNavigator } from './ui/MonthNavigator'
import { PageHeader } from './ui/PageHeader'
import { Segmented } from './ui/Segmented'
import type { Choice } from './ui/Tabs'
import { Tag } from './ui/Tag'
import { listAccounts, primaryAccountOf, type FinancialAccount } from '../api/accounts'
import type { CategoryType } from '../api/categories'
import { cancelPlannedTransfer } from '../api/plannedTransfers'
import {
  getFinancialCalendar,
  getFinancialCalendarBalances,
  bankScheduleLabel,
  getSixMonthPlanning,
  type FinancialCalendarBalanceDay,
  type FinancialCalendarBalanceResponse,
  type FinancialCalendarItem,
  type FinancialCalendarMonthlyProjectionResponse,
  type FinancialCalendarResponse,
  type FinancialCalendarStatus,
} from '../api/financialCalendar'
import { endOfMonth, formatMonthYear, startOfMonth, todayInSaoPaulo } from '../dates'
import { formatBrlDecimal, formatDate, isZeroDecimal } from '../money'
import { valuesHidden } from '../privacy'
import { useMediaQuery } from '../useMediaQuery'
import { FinancialCalendarDetails } from './FinancialCalendarDetails'
import { FinancialCalendarCardInvoices } from './FinancialCalendarCardInvoices'
import { FinancialCalendarBudgetSummary } from './FinancialCalendarBudgetSummary'
import { FinancialCalendarUpcoming } from './FinancialCalendarUpcoming'
import { OperationalError, OperationalLoading, OperationalPartial, OperationalUnavailable } from './OperationalFeedback'

type Load<T> = { kind: 'loading' } | { kind: 'loaded'; data: T } | { kind: 'error'; message: string }
type RequestLoad<T> =
  | { kind: 'loading'; requestKey: string }
  | { kind: 'loaded'; requestKey: string; data: T }
  | { kind: 'error'; requestKey: string; message: string }

type CalendarView = 'month' | 'planning'
const viewOptions: readonly Choice<CalendarView>[] = [['month', 'Mês'], ['planning', 'Próximos meses']]

const weekDays = ['Dom', 'Seg', 'Ter', 'Qua', 'Qui', 'Sex', 'Sáb']
const typeLabels: Record<CategoryType, string> = { Income: 'Receita', Expense: 'Despesa' }
const statusLabels: Record<FinancialCalendarStatus, string> = {
  Realized: 'Realizado',
  Pending: 'Pendente',
  Overdue: 'Vencido',
  NeedsReview: 'A revisar',
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'Erro desconhecido.'
}

const typeFilterLabels: Record<CategoryType, string> = { Income: 'Receitas', Expense: 'Despesas' }
function agendaAccountLabel(accountId: string, accounts: Load<FinancialAccount[]>) {
  if (!accountId) return 'Todas as contas'
  return (accounts.kind === 'loaded' ? accounts.data.find((a) => a.id === accountId)?.name : undefined) ?? 'Conta selecionada'
}

/** Visão mensal da Agenda Financeira, com detalhes e operações financeiras existentes. */
export interface CalendarFilters { month: string; /** undefined = padrão (conta principal); 'todas' = consolidado; ou o id da conta. */ account: string | undefined; type: CategoryType | '' }
type FinancialCalendarPageProps = {
  workspaceId: string; onChanged?: () => void; initialMonth?: string; onNavigateToBudgets?: (competence: string) => void; onNavigateToCards?: () => void
  /** Filtros vindos da URL (conta: undefined = padrão; 'todas' = consolidado). */
  initialAccount?: string; initialType?: CategoryType | ''; filterNotice?: string | null
  /** Informa os filtros confirmados; a primeira chamada (estado inicial) deve substituir a entrada do histórico. */
  onFiltersChange?: (filters: CalendarFilters, mode: 'push' | 'replace') => void
}

export function FinancialCalendarPage(props: FinancialCalendarPageProps) {
  return <FinancialCalendarPageContent key={props.workspaceId} {...props} />
}

function FinancialCalendarPageContent({ workspaceId, onChanged, initialMonth, onNavigateToBudgets, onNavigateToCards, initialAccount, initialType, filterNotice, onFiltersChange }: FinancialCalendarPageProps) {
  const today = todayInSaoPaulo()
  const [month, setMonth] = useState(() => initialMonth ? startOfMonth(initialMonth) : startOfMonth(today))
  const [selectedDate, setSelectedDate] = useState(today)
  const [accountId, setAccountId] = useState(initialAccount && initialAccount !== 'todas' ? initialAccount : '')
  // A conta principal é só a seleção inicial; o consolidado continua a uma escolha de distância e a escolha do usuário nunca é sobrescrita.
  const accountChosen = useRef(initialAccount !== undefined)
  const [type, setType] = useState<CategoryType | ''>(initialType ?? '')
  const [view, setView] = useState<CalendarView>('month')
  const mobile = useMediaQuery('(max-width: 40rem)')
  const [refreshKey, setRefreshKey] = useState(0)
  const [opened, setOpened] = useState<{ item: FinancialCalendarItem; trigger: HTMLElement } | null>(null)
  const [accounts, setAccounts] = useState<Load<FinancialAccount[]>>({ kind: 'loading' })
  const requestVersion = useRef(0)
  const from = month
  const through = endOfMonth(month)
  const requestKey = `${workspaceId}|${from}|${through}|${accountId}|${type}|${refreshKey}`
  const [calendarState, setCalendar] = useState<RequestLoad<FinancialCalendarResponse>>({
    kind: 'loading',
    requestKey,
  })
  // Ao mudar mês/filtro, o resultado anterior deixa de ser exibido imediatamente, sem setState síncrono no efeito.
  const calendar: RequestLoad<FinancialCalendarResponse> =
    calendarState.requestKey === requestKey ? calendarState : { kind: 'loading', requestKey }

  useEffect(() => {
    const controller = new AbortController()
    listAccounts(workspaceId, true, controller.signal)
      .then((items) => {
        if (controller.signal.aborted) return
        setAccounts({ kind: 'loaded', data: items })
        const primary = primaryAccountOf(items)
        if (primary && !accountChosen.current) setAccountId(primary.id)
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setAccounts({ kind: 'error', message: errorMessage(error) })
      })
    return () => controller.abort()
  }, [workspaceId])

  useEffect(() => {
    // Espera as contas: a conta principal define a seleção inicial e não deve haver uma consulta consolidada à toa.
    if (accounts.kind === 'loading') return
    const controller = new AbortController()
    const version = ++requestVersion.current
    getFinancialCalendar(
      workspaceId,
      from,
      through,
      { accountId: accountId || undefined, type: type || undefined },
      controller.signal,
    )
      .then((data) => {
        if (version === requestVersion.current) setCalendar({ kind: 'loaded', requestKey, data })
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted && version === requestVersion.current) {
          setCalendar({ kind: 'error', requestKey, message: errorMessage(error) })
        }
      })
    return () => controller.abort()
  }, [workspaceId, from, through, accountId, type, requestKey, refreshKey, accounts.kind])

  // Os filtros confirmados vão para a URL (a primeira chamada só normaliza a entrada atual do histórico).
  const reportFilters = useRef(onFiltersChange)
  useEffect(() => { reportFilters.current = onFiltersChange })
  const reported = useRef(false)
  useEffect(() => {
    reportFilters.current?.({ month: month.slice(0, 7), account: accountChosen.current ? accountId || 'todas' : undefined, type }, reported.current ? 'push' : 'replace')
    reported.current = true
  }, [month, accountId, type])

  const handleFinancialChange = () => {
    setRefreshKey((current) => current + 1)
    onChanged?.()
  }

  const selectMonth = (nextMonth: string, preferredDate?: string) => {
    setMonth(nextMonth)
    setSelectedDate(preferredDate ?? nextMonth)
  }

  const balance = useCalendarBalance(workspaceId, from, through, accountId, refreshKey, view === 'month' && accounts.kind !== 'loading')
  const bankDebits: FinancialCalendarItem[] = balance.kind === 'loaded' && type !== 'Income'
    ? (balance.data.pendingBankDebits ?? []).map((debit) => {
        const account = accounts.kind === 'loaded' ? accounts.data.find((item) => item.id === debit.accountId) : undefined
        return {
          id: debit.id,
          source: 'PendingBankDebit',
          type: 'Expense',
          status: debit.date < today ? 'Overdue' : 'Pending',
          date: debit.date,
          amount: debit.amount,
          description: debit.description || 'Débito bancário pendente',
          account: account ? { id: account.id, name: account.name, isActive: account.isActive } : null,
          category: null,
          currency: 'BRL',
          plannedTransactionId: null,
        }
      })
    : []
  // Juros e IOF estimados do cheque especial: já estão no saldo projetado, então aparecem no dia, ditos como estimativa.
  const overdraftCharges: FinancialCalendarItem[] = balance.kind === 'loaded' && type !== 'Income'
    ? (balance.data.projectedOverdraftCharges ?? []).map((charge) => {
        const account = accounts.kind === 'loaded' ? accounts.data.find((item) => item.id === charge.accountId) : undefined
        return {
          id: `${charge.accountId}-${charge.kind}-${charge.usageFrom}`,
          source: 'OverdraftCharge',
          type: 'Expense',
          status: 'Pending',
          date: charge.date,
          amount: charge.amount,
          description: charge.description,
          account: account ? { id: account.id, name: account.name, isActive: account.isActive } : null,
          category: null,
          currency: 'BRL',
          plannedTransactionId: null,
        }
      })
    : []
  const calendarItems = calendar.kind === 'loaded' ? [...calendar.data.items, ...bankDebits, ...overdraftCharges] : []
  const selectedItems = calendarItems.filter((item) => item.date === selectedDate)

  return (
    <section className="financial-calendar" aria-label="Agenda">
      <PageHeader
        label="Mês e visualização da agenda"
        context={view === 'month' && <MonthNavigator
          value={month.slice(0, 7)}
          current={today.slice(0, 7)}
          onChange={(value) => selectMonth(`${value}-01`, value === today.slice(0, 7) ? today : undefined)}
        />}
        secondary={<Segmented label="Visualização da agenda" options={viewOptions} value={view} onChange={setView} />}
      />
      <CalendarFiltersForm
        accountId={accountId}
        type={type}
        accounts={accounts}
        onAccountChange={(value) => { accountChosen.current = true; setAccountId(value) }}
        onTypeChange={setType}
        showTypeFilter={view === 'month'}
        notice={filterNotice}
      />

      {view === 'month' && calendar.kind === 'loading' && <OperationalLoading>Carregando agenda…</OperationalLoading>}
      {view === 'month' && calendar.kind === 'error' && (
        <OperationalError error={calendar.message} onRetry={() => setRefreshKey((current) => current + 1)} />
      )}
      {view === 'month' && calendar.kind === 'loaded' && (
        <>
          <div className="calendar-layout">
            <FinancialCalendarUpcoming
              key={requestKey}
              workspaceId={workspaceId}
              month={month}
              today={today}
              accountId={accountId}
              type={type}
              items={calendarItems}
              settled={balance.kind !== 'loading'}
              limit={mobile ? 3 : 5}
              refreshKey={refreshKey}
              onOpen={(item, trigger) => setOpened({ item, trigger })}
            />
            <FinancialCalendarGrid
              month={month}
              today={today}
              selectedDate={selectedDate}
              items={calendarItems}
              balanceDays={balance.kind === 'loaded' ? balance.data.days : []}
              onSelect={setSelectedDate}
            />
            <FinancialCalendarEvents
              date={selectedDate}
              items={selectedItems}
              onOpen={(item, trigger) => setOpened({ item, trigger })}
              onCancelPlannedTransfer={(plannedId) => { void cancelPlannedTransfer(workspaceId, plannedId).then(handleFinancialChange).catch(() => undefined) }}
            />
          </div>
          <CalendarSection title="Faturas de cartão do mês" collapsed={mobile}>
            <FinancialCalendarCardInvoices workspaceId={workspaceId} month={month} accountId={accountId} selectedDate={selectedDate} refreshKey={refreshKey} onOpenCards={onNavigateToCards} />
          </CalendarSection>
          <CalendarSection title="Totais do mês" collapsed={mobile}>
            <FinancialCalendarSummary summary={calendar.data.summary} context={[agendaAccountLabel(accountId, accounts), formatMonthYear(month), type ? `Somente ${typeFilterLabels[type].toLowerCase()}` : 'Todos os tipos de evento'].join(' · ')} />
          </CalendarSection>
          <CalendarSection title="Situação do orçamento" collapsed={mobile}>
            <FinancialCalendarBudgetSummary
              workspaceId={workspaceId}
              competence={month}
              refreshKey={refreshKey}
              onNavigateToBudgets={(competence) => onNavigateToBudgets?.(competence)}
            />
          </CalendarSection>
        </>
      )}
      {accounts.kind === 'loading' ? null : view === 'month' ? (
        <CalendarSection title="Evolução do saldo" collapsed={mobile}>
          <FinancialCalendarBalanceEvolution
            balance={balance}
            from={from}
            accountId={accountId}
            accountLabel={agendaAccountLabel(accountId, accounts)}
            selectedDate={selectedDate}
            onSelectDate={setSelectedDate}
          />
        </CalendarSection>
      ) : (
        <FinancialCalendarMonthlyPlanning
          workspaceId={workspaceId}
          from={startOfMonth(today).slice(0, 7)}
          accountId={accountId}
          refreshKey={refreshKey}
          onSelectMonth={(selectedMonth) => {
            selectMonth(`${selectedMonth}-01`)
            setView('month')
          }}
        />
      )}
      {view === 'month' && opened && (
        <FinancialCalendarDetails
          key={`${workspaceId}:${opened.item.source}:${opened.item.id}`}
          workspaceId={workspaceId}
          item={opened.item}
          returnFocus={opened.trigger}
          onClose={() => setOpened(null)}
          onChanged={handleFinancialChange}
        />
      )}
    </section>
  )
}

/** No celular, os blocos de conferência ficam recolhidos e só consultam a API ao abrir; no computador, aparecem direto. */
function CalendarSection({ title, collapsed, children }: { title: string; collapsed: boolean; children: ReactNode }) {
  const [open, setOpen] = useState(false)
  if (!collapsed) return children
  return <details className="calendar-section" open={open} onToggle={(event) => setOpen(event.currentTarget.open)}>
    <summary>{title}</summary>
    {open && children}
  </details>
}

export function FinancialCalendarMonthlyPlanning({
  workspaceId,
  from,
  accountId,
  refreshKey = 0,
  onSelectMonth,
}: {
  workspaceId: string
  from: string
  accountId: string
  refreshKey?: number
  onSelectMonth: (month: string) => void
}) {
  const requestVersion = useRef(0)
  const requestKey = `${workspaceId}|${from}|${accountId}|${refreshKey}`
  const [projectionState, setProjectionState] = useState<RequestLoad<FinancialCalendarMonthlyProjectionResponse>>({
    kind: 'loading',
    requestKey,
  })
  const projection = projectionState.requestKey === requestKey
    ? projectionState
    : { kind: 'loading' as const, requestKey }

  useEffect(() => {
    const controller = new AbortController()
    const version = ++requestVersion.current
    getSixMonthPlanning(workspaceId, from, accountId || undefined, controller.signal)
      .then((data) => {
        if (version === requestVersion.current) setProjectionState({ kind: 'loaded', requestKey, data })
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted && version === requestVersion.current) {
          setProjectionState({ kind: 'error', requestKey, message: errorMessage(error) })
        }
      })
    return () => controller.abort()
  }, [workspaceId, from, accountId, refreshKey, requestKey])

  return (
    <section className="monthly-planning" aria-labelledby="monthly-planning-title">
      <div className="monthly-planning__heading">
        <div>
          <h3 id="monthly-planning-title">Planejamento dos próximos seis meses</h3>
          <p className="meta">{accountId ? 'Conta selecionada' : 'Consolidado do orçamento'}</p>
        </div>
      </div>
      {projection.kind === 'loading' && <p className="status status--pending">Calculando planejamento financeiro…</p>}
      {projection.kind === 'error' && <p className="status status--down" role="alert">{projection.message}</p>}
      {projection.kind === 'loaded' && projection.data.summary && (
        <section aria-label="Resumo dos seis meses">
          <dl className="monthly-planning-card__values">
            <MonthlyValue label="Receitas no horizonte" value={projection.data.summary.totalIncome} />
            <MonthlyValue label="Despesas no horizonte (incluem cartões)" value={projection.data.summary.totalExpense} />
            <MonthlyValue label="Pior saldo final" value={projection.data.summary.lowestClosingBalance} />
          </dl>
          <p>Competência com menor fechamento: {projection.data.summary.lowestBalanceMonth ?? 'Não disponível'} · Meses acima da meta: {projection.data.summary.monthsOverBudget} · Meses com saldo negativo: {projection.data.summary.monthsWithNegativeBalance}</p>
        </section>
      )}
      {projection.kind === 'loaded' && (
        <div className="monthly-planning__grid">
          {projection.data.months.map((item) => {
            const negative = item.closingBalance?.startsWith('-') ?? false
            const atRisk = item.firstNegativeProjectedDate !== null
            return (
              <article key={item.month} className={`monthly-planning-card${negative || atRisk ? ' monthly-planning-card--risk' : ''}`}>
                <button type="button" className="monthly-planning-card__month" onClick={() => onSelectMonth(item.month)}>
                  {formatMonthYear(`${item.month}-01`)}
                  <span>Abrir calendário</span>
                </button>
                <dl className="monthly-planning-card__values">
                  <MonthlyValue label="Entrou na conta em receitas" value={item.realizedIncome} />
                  <MonthlyValue label="Saiu da conta em despesas" value={item.realizedExpense} />
                  <MonthlyValue label="Receitas pendentes" value={item.pendingIncome} />
                  <MonthlyValue label="Despesas pendentes" value={item.pendingExpense} />
                  <MonthlyValue label="Cartões pagos (incluídos nas despesas)" value={item.cardPayments ?? null} />
                  <MonthlyValue label="Cartões ainda devidos (incluídos nas pendências)" value={item.creditCardOutstanding ?? null} />
                  <MonthlyValue label="Despesas fixas — classificação não disponível" value={item.fixedExpenses ?? null} />
                  <MonthlyValue label="Meta por categorias" value={item.budgetTarget ?? null} />
                  <MonthlyValue label="Consumo nas categorias com meta" value={item.budgetConsumption ?? null} />
                  <MonthlyValue label="Saldo de fechamento" value={item.closingBalance} negative={negative} />
                  <MonthlyValue label="Menor saldo projetado" value={item.minimumProjectedBalance} negative={item.minimumProjectedBalance?.startsWith('-')} />
                </dl>
                {item.periodKind && <p>{item.periodKind === 'Current' ? 'Mês atual · realizado + pendências restantes' : item.periodKind === 'Future' ? 'Mês futuro · compromissos conhecidos' : 'Mês histórico · realizado'}</p>}
                <p>{item.budgetStatus === 'Exceeded' ? 'Meta ultrapassada' : item.budgetStatus === 'LimitReached' ? 'Meta atingida' : item.budgetStatus === 'ApproachingLimit' ? 'Próximo da meta' : item.budgetStatus === 'WithinBudget' ? 'Dentro da meta' : 'Sem meta definida'}</p>
                {(item.creditCardProjectionComplete === false || item.debtProjectionComplete === false) && <OperationalPartial reasons={[...(item.creditCardProjectionComplete === false ? ['CardObligationUnallocated'] : []), ...(item.debtProjectionComplete === false ? ['DebtCoverageIncomplete'] : [])]} />}
                {item.unavailableReason ? (
                  <p className="monthly-planning-card__status monthly-planning-card__status--unavailable">
                    Saldo indisponível: {balanceUnavailableMessage(item.unavailableReason).toLowerCase()}
                  </p>
                ) : item.minimumProjectedBalance === null ? (
                  <p className="monthly-planning-card__status">Competência histórica · saldo realizado</p>
                ) : atRisk ? (
                  <p className="monthly-planning-card__status monthly-planning-card__status--risk">
                    {item.alreadyNegative
                      ? item.periodKind === 'Future' ? 'Risco: o mês já começa negativo' : 'Risco: o saldo já está negativo'
                      : <>Risco: primeiro saldo negativo em {formatDate(item.firstNegativeProjectedDate!)}</>}
                  </p>
                ) : (
                  <p className="monthly-planning-card__status">Sem saldo negativo projetado</p>
                )}
                {(item.overdueIncome !== '0.00' || item.overdueExpense !== '0.00') && (
                  <p className="monthly-planning-card__overdue">
                    Pendências vencidas: receitas {formatBrlDecimal(item.overdueIncome)} · despesas {formatBrlDecimal(item.overdueExpense)}
                  </p>
                )}
              </article>
            )
          })}
        </div>
      )}
    </section>
  )
}

function MonthlyValue({ label, value, negative = false }: { label: string; value: string | null; negative?: boolean }) {
  return (
    <div>
      <dt>{label}</dt>
      <dd className={negative ? 'amount amount--negative' : 'amount'}>
        {value === null ? 'Não disponível' : formatBrlDecimal(value)}
      </dd>
    </div>
  )
}

function useCalendarBalance(workspaceId: string, from: string, through: string, accountId: string, refreshKey: number, enabled: boolean) {
  const requestVersion = useRef(0)
  const requestKey = `${workspaceId}|${from}|${through}|${accountId}|${refreshKey}`
  const [balanceState, setBalanceState] = useState<RequestLoad<FinancialCalendarBalanceResponse>>({
    kind: 'loading',
    requestKey,
  })
  const balance: RequestLoad<FinancialCalendarBalanceResponse> =
    balanceState.requestKey === requestKey ? balanceState : { kind: 'loading', requestKey }

  useEffect(() => {
    if (!enabled) return
    const controller = new AbortController()
    const version = ++requestVersion.current
    getFinancialCalendarBalances(workspaceId, from, through, accountId || undefined, controller.signal)
      .then((data) => {
        if (version === requestVersion.current) setBalanceState({ kind: 'loaded', requestKey, data })
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted && version === requestVersion.current) {
          setBalanceState({ kind: 'error', requestKey, message: errorMessage(error) })
        }
      })
    return () => controller.abort()
  }, [workspaceId, from, through, accountId, requestKey, refreshKey, enabled])

  return balance
}

function FinancialCalendarBalanceEvolution({ balance, from, accountId, accountLabel, selectedDate, onSelectDate }: {
  balance: RequestLoad<FinancialCalendarBalanceResponse>
  from: string
  accountId: string
  accountLabel?: string
  selectedDate: string
  onSelectDate?: (date: string) => void
}) {
  return (
    <section className="balance-evolution" aria-labelledby="balance-evolution-title">
      <div className="balance-evolution__heading">
        <div>
          <h3 id="balance-evolution-title">Evolução do saldo</h3>
          <p className="meta">{accountLabel ?? (accountId ? 'Conta selecionada' : 'Consolidado do orçamento')} · {formatMonthYear(from)} · Histórico realizado e projeção · Independente do tipo de evento</p>
        </div>
        <div className="balance-evolution__legend" aria-label="Legenda da evolução">
          <span><i className="balance-line-sample" /> Histórico realizado</span>
          <span><i className="balance-line-sample balance-line-sample--projected" /> Projeção</span>
          <span><i className="balance-point-sample balance-point-sample--negative" /> Saldo negativo</span>
          <span><i className="balance-point-sample balance-point-sample--overdue">!</i> Pendências vencidas</span>
        </div>
      </div>

      {balance.kind === 'loading' && <p className="status status--pending">Calculando evolução do saldo…</p>}
      {balance.kind === 'error' && <p className="status status--down" role="alert">{balance.message}</p>}
      {balance.kind === 'loaded' && <FinancialCalendarBalanceContent balance={balance.data} selectedDate={selectedDate} onSelectDate={onSelectDate} />}
    </section>
  )
}

function FinancialCalendarBalanceContent({
  balance,
  selectedDate,
  onSelectDate,
}: {
  balance: FinancialCalendarBalanceResponse
  selectedDate: string
  onSelectDate?: (date: string) => void
}) {
  if (balance.unavailableReason) {
    return (
      <OperationalUnavailable reasons={[balance.unavailableReason]} />
    )
  }

  const points = balance.days.flatMap((day, index) => {
    if (day.closingBalance === null || day.chartPosition === null) return []
    const x = balance.days.length === 1 ? 500 : 20 + (index * 960) / (balance.days.length - 1)
    const y = 20 + day.chartPosition * 0.2
    return [{ day, x, y }]
  })
  const realized = points.filter((point) => point.day.kind === 'Realized')
  const projectedOnly = points.filter((point) => point.day.kind === 'Projected')
  const projected = projectedOnly.length > 0 && realized.length > 0
    ? [realized[realized.length - 1], ...projectedOnly]
    : projectedOnly
  const pointText = (values: typeof points) => values.map((point) => `${point.x},${point.y}`).join(' ')

  return (
    <>
      <div className="balance-risk" aria-label="Indicadores de risco">
        <BalanceIndicator label="Saldo no início do período" value={balance.openingBalance} />
        <BalanceIndicator label="Menor saldo projetado" value={balance.risk.minimumProjectedBalance} />
        <div className="summary-value">
          <span>Primeiro saldo projetado negativo</span>
          <strong>{balance.risk.alreadyNegative ? 'Já negativo' : balance.risk.firstNegativeProjectedDate ? formatDate(balance.risk.firstNegativeProjectedDate) : 'Não identificado'}</strong>
        </div>
        <BalanceIndicator label="Saldo projetado no encerramento" value={balance.risk.endingProjectedBalance} />
      </div>

      <div className="balance-chart-wrap">
        <svg
          className="balance-chart"
          viewBox="0 0 1000 240"
          preserveAspectRatio="none"
          role={onSelectDate ? 'group' : 'img'}
          aria-label="Gráfico da evolução diária do saldo; os valores completos estão na tabela seguinte"
        >
          {realized.length > 1 && <polyline className="balance-chart__line" points={pointText(realized)} />}
          {projected.length > 1 && <polyline className="balance-chart__line balance-chart__line--projected" points={pointText(projected)} />}
          {points.map(({ day, x, y }) => (
            <circle
              key={day.date}
              cx={x}
              cy={y}
              r={day.date === selectedDate ? 10 : 6}
              role={onSelectDate ? 'button' : undefined}
              tabIndex={onSelectDate ? 0 : undefined}
              aria-label={onSelectDate ? `Selecionar ${formatDate(day.date)}: ${day.kind === 'Realized' ? 'Realizado' : 'Projetado'}, ${formatBrlDecimal(day.closingBalance!)}${day.hasOverduePending ? ', com pendências vencidas' : ''}` : undefined}
              aria-pressed={onSelectDate ? day.date === selectedDate : undefined}
              onClick={() => onSelectDate?.(day.date)}
              onKeyDown={(event) => {
                if (onSelectDate && (event.key === 'Enter' || event.key === ' ')) {
                  event.preventDefault()
                  onSelectDate(day.date)
                }
              }}
              className={`balance-chart__point balance-chart__point--${day.kind.toLowerCase()}${day.isNegative ? ' balance-chart__point--negative' : ''}${day.hasOverduePending ? ' balance-chart__point--overdue' : ''}${day.date === selectedDate ? ' balance-chart__point--selected' : ''}`}
            >
              <title>{`${formatDate(day.date)}: ${formatBrlDecimal(day.closingBalance!)}`}</title>
            </circle>
          ))}
        </svg>
      </div>

      <details className="balance-days">
        <summary>Valores dia a dia</summary>
        <div className="balance-table-wrap" role="region" aria-label="Valores diários da evolução do saldo" tabIndex={0}>
          <table className="balance-table">
            <caption className="sr-only">Valores diários da evolução do saldo</caption>
            <thead>
              <tr><th>Data</th><th>Base</th><th>Receitas</th><th>Despesas</th><th>Transferências</th><th>Fechamento</th></tr>
            </thead>
            <tbody>
              {balance.days.map((day) => <BalanceDayRow key={day.date} day={day} selected={day.date === selectedDate} />)}
            </tbody>
          </table>
        </div>
      </details>
    </>
  )
}

function BalanceIndicator({ label, value }: { label: string; value: string | null }) {
  return (
    <div className={`summary-value${value?.startsWith('-') ? ' summary-value--overdue' : ''}`}>
      <span>{label}</span>
      <strong>{value === null ? 'Não disponível' : formatBrlDecimal(value)}</strong>
    </div>
  )
}

function BalanceDayRow({ day, selected }: { day: FinancialCalendarBalanceDay; selected: boolean }) {
  const transferText = day.transferIn === null || day.transferOut === null
    ? '—'
    : `Entrada ${formatBrlDecimal(day.transferIn)} · saída ${formatBrlDecimal(day.transferOut)}`
  return (
    <tr className={`${selected ? 'balance-table__selected ' : ''}${day.isNegative ? 'balance-table__negative' : ''}`}>
      <th scope="row">{formatDate(day.date)}{selected ? ' (selecionado)' : ''}</th>
      <td>{day.kind === 'Realized' ? 'Realizado' : 'Projetado'}{day.hasOverduePending
        ? day.kind === 'Realized' ? ' · pendências vencidas não incluídas no saldo' : ' · inclui pendências vencidas'
        : ''}</td>
      <td>{day.income === null ? '—' : formatBrlDecimal(day.income)}</td>
      <td>{day.expense === null ? '—' : formatBrlDecimal(day.expense)}</td>
      <td>{transferText}</td>
      <td className={day.isNegative ? 'amount amount--negative' : 'amount'}>
        {day.closingBalance === null ? '—' : formatBrlDecimal(day.closingBalance)}
      </td>
    </tr>
  )
}

function balanceUnavailableMessage(reason: FinancialCalendarBalanceResponse['unavailableReason']): string {
  return reason === 'BeforeOpeningBalanceDate'
    ? 'Evolução indisponível: o período começa antes da referência do saldo inicial.'
    : 'Evolução indisponível: existe conta sem saldo inicial configurado.'
}

function CalendarFiltersForm({ accountId, type, accounts, onAccountChange, onTypeChange, showTypeFilter, notice }: {
  accountId: string
  type: CategoryType | ''
  accounts: Load<FinancialAccount[]>
  onAccountChange: (value: string) => void
  onTypeChange: (value: CategoryType | '') => void
  showTypeFilter: boolean
  notice?: string | null
}) {
  return (
    <>
      <div className="calendar-filters">
        <label>
          Conta
          <select value={accountId} onChange={(event) => onAccountChange(event.target.value)} disabled={accounts.kind === 'loading'}>
            <option value="">Todas as contas</option>
            {accounts.kind === 'loaded' &&
              accounts.data.map((account) => (
                <option key={account.id} value={account.id}>
                  {account.name}{account.isActive ? '' : ' (inativa)'}
                </option>
              ))}
          </select>
        </label>
        {showTypeFilter && (
          <label>
            Tipo
            <select value={type} onChange={(event) => onTypeChange(event.target.value as CategoryType | '')}>
              <option value="">Todas</option>
              <option value="Income">Receitas</option>
              <option value="Expense">Despesas</option>
            </select>
          </label>
        )}
      </div>
      {notice && <p role="status" className="meta calendar-filters__notice">{notice}</p>}
      {accounts.kind === 'error' && <p className="field-error">{accounts.message}</p>}
    </>
  )
}

export function FinancialCalendarSummary({ summary, context }: { summary: FinancialCalendarResponse['summary']; context?: string }) {
  // O total só acrescenta algo quando há devolução ou transferência; igual ao componente, seria o mesmo número duas vezes.
  const totals: SummaryItem[] = [
    { label: 'Entrou na conta em receitas', value: summary.realizedIncome, kind: 'income' },
    { label: 'Saiu da conta em despesas', value: summary.realizedExpense, kind: 'expense' },
    { label: 'Devoluções (já abatidas das despesas, fora das receitas)', value: summary.realizedRefunds, kind: 'income', optional: true },
    { label: 'Transferências recebidas (não são receita)', value: summary.transfersReceived, kind: 'income', optional: true },
    { label: 'Transferências enviadas (não são despesa)', value: summary.transfersSent, kind: 'expense', optional: true },
    { label: 'Transferências entre as contas (neutralizadas no consolidado)', value: summary.transfersInternal, kind: 'income', optional: true },
    { label: 'Total que entrou na conta (receitas + devoluções + transferências recebidas)', value: summary.totalInflows === summary.realizedIncome ? undefined : summary.totalInflows, kind: 'income', optional: true },
    { label: 'Total que saiu da conta (despesas + devoluções abatidas + transferências enviadas)', value: summary.totalOutflows === summary.realizedExpense ? undefined : summary.totalOutflows, kind: 'expense', optional: true },
    { label: 'Receitas pendentes', value: summary.pendingIncome, kind: 'income', planned: true },
    { label: 'Despesas pendentes', value: summary.pendingExpense, kind: 'expense', planned: true },
    { label: 'Receitas vencidas', value: summary.overdueIncome, kind: 'income', overdue: true },
    { label: 'Despesas vencidas', value: summary.overdueExpense, kind: 'expense', overdue: true },
  ]
  const isZero = (item: SummaryItem) => !item.value || isZeroDecimal(item.value)
  const zeroed = totals.filter((item) => isZero(item) && !item.optional).map((item) => item.label.toLowerCase())
  return (
    <section className="calendar-summary" aria-label="Resumo financeiro do mês">
      {context && <p className="meta calendar-summary__context">{context}</p>}
      {totals.filter((item) => !isZero(item)).map((item) => <SummaryValue key={item.label} {...item} value={item.value!} />)}
      {zeroed.length > 0 && <p className="meta calendar-summary__context">Sem valor neste mês: {zeroed.join(', ')}.</p>}
    </section>
  )
}

interface SummaryItem { label: string; value: string | undefined; kind: 'income' | 'expense'; planned?: boolean; overdue?: boolean; /** Ausente do resumo quando zerado. */ optional?: boolean }

function SummaryValue({
  label,
  value,
  kind,
  planned = false,
  overdue = false,
}: {
  label: string
  value: string
  kind: 'income' | 'expense'
  planned?: boolean
  overdue?: boolean
}) {
  return (
    <div className={`summary-value summary-value--${kind}${planned ? ' summary-value--planned' : ''}${overdue ? ' summary-value--overdue' : ''}`}>
      <span>{label}</span>
      <strong>{kind === 'income' ? '↑' : '↓'} {formatBrlDecimal(value)}</strong>
    </div>
  )
}

export function FinancialCalendarGrid({
  month,
  today,
  selectedDate,
  items,
  balanceDays = [],
  onSelect,
}: {
  month: string
  today: string
  selectedDate: string
  items: FinancialCalendarItem[]
  /** Saldo de fim de dia da evolução (API), mostrado na própria grade (F6); vazio enquanto carrega ou indisponível. */
  balanceDays?: FinancialCalendarBalanceDay[]
  onSelect: (date: string) => void
}) {
  const days = useMemo(() => buildMonthDays(month), [month])
  const balanceByDate = useMemo(() => new Map(balanceDays.map((day) => [day.date, day])), [balanceDays])
  const byDate = useMemo(() => {
    const result = new Map<string, FinancialCalendarItem[]>()
    for (const item of items) result.set(item.date, [...(result.get(item.date) ?? []), item])
    return result
  }, [items])

  return (
    <section className="calendar-grid-section" aria-label={`Calendário de ${formatMonthYear(month)}`}>
      <div className="calendar-weekdays" aria-hidden="true">
        {weekDays.map((day) => <span key={day}>{day}</span>)}
      </div>
      <div className="calendar-grid" role="grid">
        {days.map((date, index) =>
          date ? (
            <FinancialCalendarDay
              key={date}
              date={date}
              today={today}
              selected={date === selectedDate}
              items={byDate.get(date) ?? []}
              balance={balanceByDate.get(date)}
              onSelect={onSelect}
            />
          ) : (
            <span key={`empty-${index}`} className="calendar-day calendar-day--empty" aria-hidden="true" />
          ),
        )}
      </div>
      <div className="calendar-legend" aria-label="Legenda dos indicadores">
        <span><i className="calendar-marker calendar-marker--realized">✓</i> Realizado</span>
        <span><i className="calendar-marker calendar-marker--pending">○</i> Pendente</span>
        <span><i className="calendar-marker calendar-marker--overdue">!</i> Vencido</span>
        <span>↑ Receita</span>
        <span>↓ Despesa</span>
        <span><b className="calendar-day__balance calendar-day__balance--negative">−1,2 mil</b> Saldo no fim do dia (negativo em destaque)</span>
      </div>
    </section>
  )
}

/** Saldo compacto para a célula do dia ("−1,2 mil"); o valor exato está no rótulo acessível e na tabela da evolução. */
const compactFormat = new Intl.NumberFormat('pt-BR', { notation: 'compact', maximumFractionDigits: 1 })
const compactMoney = (value: string) => valuesHidden() ? '•••' : compactFormat.format(Number(value)).replace('-', '−')

export function FinancialCalendarDay({
  date,
  today,
  selected,
  items,
  balance,
  onSelect,
}: {
  date: string
  today: string
  selected: boolean
  items: FinancialCalendarItem[]
  balance?: FinancialCalendarBalanceDay
  onSelect: (date: string) => void
}) {
  const closing = balance?.closingBalance ?? null
  const balanceText = closing === null ? '' : `; saldo ${balance?.kind === 'Realized' ? 'no fim do dia' : 'projetado no fim do dia'} ${formatBrlDecimal(closing)}`
  const label = `${formatDate(date)}: ${items.length === 0 ? 'sem acontecimentos' : `${items.length} acontecimento${items.length === 1 ? '' : 's'}`}${balanceText}`
  return (
    <button
      type="button"
      role="gridcell"
      className={`calendar-day${date === today ? ' calendar-day--today' : ''}${selected ? ' calendar-day--selected' : ''}${balance?.isNegative ? ' calendar-day--negative' : ''}`}
      aria-label={label}
      aria-current={date === today ? 'date' : undefined}
      aria-pressed={selected}
      onClick={() => onSelect(date)}
    >
      <span className="calendar-day__number">{Number(date.slice(-2))}</span>
      <span className="calendar-day__markers" aria-hidden="true">
        {items.slice(0, 4).map((item) => (
          <i key={`${item.source}-${item.id}`} className={`calendar-marker calendar-marker--${item.status.toLowerCase()}`}>
            {item.status === 'Realized' ? '✓' : item.status === 'Overdue' ? '!' : '○'}
            {item.type === 'Income' ? '↑' : '↓'}
          </i>
        ))}
        {items.length > 4 && <small>+{items.length - 4}</small>}
      </span>
      {closing !== null && <b className={`calendar-day__balance${balance?.isNegative ? ' calendar-day__balance--negative' : ''}`} aria-hidden="true">{compactMoney(closing)}</b>}
    </button>
  )
}

export function FinancialCalendarEvents({
  date,
  items,
  onOpen,
  onCancelPlannedTransfer,
}: {
  date: string
  items: FinancialCalendarItem[]
  onOpen: (item: FinancialCalendarItem, trigger: HTMLButtonElement) => void
  onCancelPlannedTransfer?: (plannedTransferId: string) => void
}) {
  return (
    <section className="calendar-events" aria-live="polite" aria-labelledby="calendar-events-title">
      <h3 id="calendar-events-title">Compromissos de {formatDate(date)}</h3>
      {items.length === 0 ? (
        <p className="meta">Nenhum acontecimento nesta data.</p>
      ) : (
        <ul className="calendar-event-list">
          {items.map((item) => (
            <li key={`${item.source}-${item.id}`} className={`calendar-event calendar-event--${item.status.toLowerCase()}`}>
              <div className="calendar-event__main">
                <span className="calendar-event__description">{item.description}</span>
                <strong className={item.type === 'Income' ? 'amount amount--income' : 'amount amount--negative'}>
                  {item.type === 'Income' ? '+' : '−'}{formatBrlDecimal(item.amount)}
                </strong>
              </div>
              <div className="calendar-event__meta">
                <span>{item.source === 'Transfer' ? (item.type === 'Income' ? 'Transferência recebida' : 'Transferência enviada') : typeLabels[item.type]}</span>
                <span>{item.account?.name ?? 'Sem conta atribuída'}{item.account && !item.account.isActive ? ' (inativa)' : ''}</span>
                {item.source === 'PendingBankDebit' && <span>Débito bancário incluído na projeção do saldo</span>}
                {item.source === 'OverdraftCharge' && <span>Estimado pela taxa da conta; sai quando o banco debitar</span>}
                {item.category && <span>{item.category.name}{item.category.isActive ? '' : ' (inativa)'}</span>}
              </div>
              <Tag tone={item.status === 'Overdue' ? 'danger' : 'neutral'}>{bankScheduleLabel(item, todayInSaoPaulo()) ?? statusLabels[item.status]}</Tag>
              {item.source === 'Transfer' && item.plannedTransferId && item.allowedActions?.includes('CancelPlannedTransfer') && onCancelPlannedTransfer && (
                <button type="button" onClick={() => onCancelPlannedTransfer(item.plannedTransferId!)}>Cancelar previsão de transferência</button>
              )}
              {item.source !== 'Transfer' && item.source !== 'PendingBankDebit' && item.source !== 'OverdraftCharge' && <button
                type="button"
                className="button--link calendar-event__details"
                onClick={(event) => onOpen(item, event.currentTarget)}
                aria-label={`Ver detalhes de ${item.description}`}
              >
                Ver detalhes
              </button>}
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

function buildMonthDays(month: string): Array<string | null> {
  const [year, monthNumber] = month.split('-').map(Number)
  const count = Number(endOfMonth(month).slice(-2))
  const firstWeekDay = new Date(Date.UTC(year, monthNumber - 1, 1)).getUTCDay()
  const result: Array<string | null> = Array(firstWeekDay).fill(null)
  for (let day = 1; day <= count; day += 1) {
    result.push(`${month.slice(0, 7)}-${String(day).padStart(2, '0')}`)
  }
  while (result.length % 7 !== 0) result.push(null)
  return result
}
