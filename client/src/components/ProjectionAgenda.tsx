import { useEffect, useState, type ReactNode } from 'react'
import { getAgendaMonths, type FinancialCalendarMonthlyProjectionMonth as AgendaMonth, type FinancialCalendarMonthlyProjectionResponse as AgendaMonths } from '../api/financialCalendar'
import { formatMonthYear } from '../dates'
import { formatDate } from '../money'
import { money } from './monthlyPlanText'
import { OperationalError, OperationalLoading, OperationalPartial } from './OperationalFeedback'

type Load = { key: string; state: 'loaded'; data: AgendaMonths } | { key: string; state: 'error'; error: unknown }
export interface AgendaLoad { data: AgendaMonths | null; error: unknown; request: () => void; retry: () => void }

/** Entradas e saídas da Agenda nos mesmos meses e conta da projeção. Uma consulta só, feita quando a pessoa abre o primeiro bloco que a usa. */
export function useAgendaMonths(workspaceId: string, from: string, months: number, accountId: string | null, version: string): AgendaLoad {
  const [wanted, setWanted] = useState(false)
  const [reload, setReload] = useState(0)
  const [loaded, setLoaded] = useState<Load | null>(null)
  const key = `${workspaceId}|${from}|${months}|${accountId ?? ''}|${version}|${reload}`
  useEffect(() => {
    if (!wanted || months === 0) return
    const controller = new AbortController()
    getAgendaMonths(workspaceId, from, months, accountId ?? undefined, controller.signal)
      .then(data => { if (!controller.signal.aborted) setLoaded({ key, state: 'loaded', data }) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setLoaded({ key, state: 'error', error }) })
    return () => controller.abort()
  }, [wanted, workspaceId, from, months, accountId, key])
  const current = loaded?.key === key ? loaded : null
  return { data: current?.state === 'loaded' ? current.data : null, error: current?.state === 'error' ? current.error : null, request: () => setWanted(true), retry: () => setReload(value => value + 1) }
}

const budgetText: Record<string, string> = { Exceeded: 'Meta ultrapassada', LimitReached: 'Meta atingida', ApproachingLimit: 'Próximo da meta', WithinBudget: 'Dentro da meta' }
const isZero = (value: string) => !/[1-9]/.test(value)

const monthRows: { label: string; cell: (month: AgendaMonth) => string }[] = [
  { label: 'Entrou na conta em receitas', cell: m => money(m.realizedIncome) },
  { label: 'Receitas pendentes', cell: m => money(m.pendingIncome) },
  { label: 'Saiu da conta em despesas', cell: m => money(m.realizedExpense) },
  { label: 'Despesas pendentes', cell: m => money(m.pendingExpense) },
  { label: 'Faturas pagas (já nas despesas)', cell: m => money(m.cardPayments ?? null) },
  { label: 'Faturas ainda devidas (já nas pendentes)', cell: m => money(m.creditCardOutstanding ?? null) },
  { label: 'Meta das categorias', cell: m => money(m.budgetTarget ?? null) },
  { label: 'Consumo nas categorias com meta', cell: m => money(m.budgetConsumption ?? null) },
  { label: 'Situação da meta', cell: m => budgetText[m.budgetStatus ?? ''] ?? 'Sem meta definida' },
  { label: 'Menor saldo projetado', cell: m => money(m.minimumProjectedBalance) },
]

/** Quando o saldo fica negativo. Um mês que já começa negativo não tem "primeiro dia negativo". */
function negativeText(month: AgendaMonth): string | null {
  if (month.unavailableReason) return month.unavailableReason === 'BeforeOpeningBalanceDate' ? 'Saldo indisponível: o mês é anterior ao saldo inicial.' : 'Saldo indisponível: há conta sem saldo inicial.'
  if (month.minimumProjectedBalance === null) return null // mês encerrado: só há realizado
  if (month.firstNegativeProjectedDate === null) return 'Sem saldo negativo projetado neste mês.'
  if (month.alreadyNegative) return month.periodKind === 'Future' ? 'O mês já começa com saldo negativo.' : 'O saldo já está negativo.'
  return `Primeiro saldo negativo em ${formatDate(month.firstNegativeProjectedDate)}.`
}

function AgendaBlock({ title, load, className, children }: { title: string; className?: string; load: AgendaLoad; children: (data: AgendaMonths) => ReactNode }) {
  return <details className={className} onToggle={event => { if (event.currentTarget.open) load.request() }}><summary>{title}</summary>
    {load.data ? children(load.data) : load.error ? <OperationalError error={load.error} onRetry={load.retry} /> : <OperationalLoading>Carregando as entradas e saídas…</OperationalLoading>}
  </details>
}

function MonthEntries({ month }: { month: AgendaMonth }) {
  const negative = negativeText(month)
  const reasons = [...(month.creditCardProjectionComplete === false ? ['CardObligationUnallocated'] : []), ...(month.debtProjectionComplete === false ? ['DebtCoverageIncomplete'] : [])]
  return <>
    <dl className="proj-rows">{monthRows.map(row => <div key={row.label}><dt>{row.label}</dt><dd>{row.cell(month)}</dd></div>)}</dl>
    {negative && <p className="meta">{negative}</p>}
    {!(isZero(month.overdueIncome) && isZero(month.overdueExpense)) && <p className="proj-worse" role="note">Pendências vencidas: receitas {money(month.overdueIncome)} · despesas {money(month.overdueExpense)}</p>}
    {reasons.length > 0 && <OperationalPartial reasons={reasons} />}
  </>
}

/** O que entrou, saiu e falta no mês, como na Agenda. Vale para o que já é conhecido. */
export const MonthEntriesBlock = ({ competence, load }: { competence: string; load: AgendaLoad }) => <AgendaBlock title="Entradas e saídas da conta" load={load}>{data => {
  const month = data.months.find(item => item.month === competence)
  return month ? <MonthEntries month={month} /> : <p className="meta">Sem dados da Agenda para este mês.</p>
}}</AgendaBlock>

/** Totais do período consultado, somados pela API. */
export const PeriodEntriesBlock = ({ load }: { load: AgendaLoad }) => <AgendaBlock title="Entradas e saídas do período" className="proj-block" load={load}>{({ summary }) => summary
  ? <dl className="proj-rows">{([
    ['Receitas no período', money(summary.totalIncome)],
    ['Despesas no período (incluem faturas)', money(summary.totalExpense)],
    ['Menor saldo no fim de um mês', summary.lowestBalanceMonth ? `${money(summary.lowestClosingBalance)} em ${formatMonthYear(`${summary.lowestBalanceMonth}-01`)}` : 'Indisponível'],
    ['Meses acima da meta das categorias', String(summary.monthsOverBudget)],
    ['Meses com saldo negativo em algum dia', String(summary.monthsWithNegativeBalance)],
  ] as const).map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>
  : <p className="meta">Resumo indisponível para este período.</p>}</AgendaBlock>
