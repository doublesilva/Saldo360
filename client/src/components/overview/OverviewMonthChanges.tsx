import { useCallback, useState } from 'react'
import { getMonthChanges, type MonthChange, type MonthChanges, type MonthDateShift } from '../../api/monthChanges'
import type { PlanActualScopeChoice } from '../../api/planActual'
import { endOfMonth } from '../../dates'
import { isNegativeDecimal } from '../../money'
import { Icon } from '../Icon'
import { IndicatorItems } from './IndicatorItems'
import type { Go } from './Overview'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { dayMonth, money, monthName } from './overviewText'
import { useLoad } from './useLoad'

const reasonText: Record<string, string> = {
  PreviousHistoryIncomplete: 'o histórico do banco não cobre todo o mês anterior',
  SyncBehind: 'há conta sem sincronização recente',
  EstimatedCompetence: 'há compras de cartão com a fatura estimada',
  Uncategorized: 'há gastos sem categoria',
}
const absolute = (value: string) => money(value.replace(/^-/, ''))
const entries = (count: number | null) => `${count ?? 0} ${count === 1 ? 'lançamento' : 'lançamentos'}`
const label = (change: MonthChange) => `${change.name}: ${absolute(change.difference)} a ${isNegativeDecimal(change.difference) ? 'menos' : 'mais'}`

/** O mês inteiro, para levar o recorte à tela de lançamentos ou à revisão. */
const monthRange = (competence: string) => ({ from: `${competence}-01`, to: endOfMonth(`${competence}-01`) })

function causeText({ cause, kind }: MonthChange, previousMonth: string): string {
  const name = cause.description ?? ''
  switch (cause.code) {
    case 'FixedAmount': return `Conta fixa ${name}: de ${money(cause.previous)} para ${money(cause.current)}.`
    case 'NewEntry': return `Maior motivo: ${name}, ${money(cause.current)}. Não houve em ${previousMonth}.`
    case 'MissingEntry': return `Maior motivo: ${name}, ${money(cause.previous)} em ${previousMonth} e nada neste período.`
    case 'EntryAmount': return `Maior motivo: ${name}, de ${money(cause.previous)} para ${money(cause.current)}.`
    case 'EntryCount': return `${entries(cause.currentCount)}; em ${previousMonth}, ${cause.previousCount ?? 0}.`
    default: return kind === 'Income' ? 'A diferença está espalhada: nenhuma entrada explica sozinha.' : 'A diferença está espalhada: nenhum gasto explica sozinho.'
  }
}

function shiftText(shift: MonthDateShift, current: MonthChanges, previousMonth: string): string {
  const verb = shift.type === 'Income' ? 'recebido' : 'pago'
  const name = `${shift.description} (${money(shift.amount)})`
  if (shift.side === 'Current') return `${name}: o de ${previousMonth} foi ${verb} em ${dayMonth(shift.otherDate!)}.`
  return shift.otherDate ? `${name}: o de ${monthName(current.competence)} foi ${verb} em ${dayMonth(shift.otherDate)}.` : `${name}: ainda não ${shift.type === 'Income' ? 'entrou' : 'saiu'} neste mês.`
}

/**
 * FINUX-65, "O que mudou": até três variações contra o mesmo período do mês anterior, com a causa e o caminho para os lançamentos. Os números e a causa vêm do servidor. No celular fica recolhido
 * em uma linha com a maior variação. A falha deste bloco não afeta o resto da página.
 */
export function OverviewMonthChanges({ workspaceId, competence, scope, accountId, refreshKey, ready, compact, onNavigate }: {
  workspaceId: string; competence: string; scope: PlanActualScopeChoice; /** Conta do recorte (nula no consolidado), para o caminho até os lançamentos. */ accountId: string | null
  refreshKey: number; /** A Visão Geral já respondeu: este bloco nunca atrasa o conteúdo principal. */ ready: boolean; compact: boolean; onNavigate: Go
}) {
  const { load, retry } = useLoad(`${workspaceId}|${competence}|${scope.kind}:${scope.accountId ?? ''}|${refreshKey}`,
    useCallback((signal: AbortSignal) => getMonthChanges(workspaceId, competence, scope, signal), [workspaceId, competence, scope]), ready)
  const [open, setOpen] = useState(false)
  const data = load.state === 'loaded' ? load.data : null

  const body = load.state === 'loading' ? <><LoadingNote>Comparando com o mês anterior</LoadingNote><Skeleton width="80%" height="1.2rem" /><Skeleton width="100%" height="1rem" /></>
    : load.state === 'error' ? <p className="ov-empty">Não foi possível comparar os meses. <button type="button" className="ov-link" onClick={retry}>Tentar novamente</button></p>
      : <Comparison data={load.data} accountId={accountId} onNavigate={onNavigate} />
  if (compact) {
    const top = data?.changes[0]
    const summary = load.state === 'loading' ? 'comparando…' : load.state === 'error' ? 'indisponível' : top ? label(top) : data!.state === 'Unavailable' ? 'sem comparação' : 'nada relevante'
    return <details className="ov-details ov-more ov-changes" open={open} onToggle={event => setOpen(event.currentTarget.open)}>
      <summary><span>O que mudou <span className="ov-changes__top">{summary}</span></span></summary>
      <div className="ov-card">{body}</div>
    </details>
  }
  return <section className="ov-card ov-changes" aria-labelledby="ov-changes-title" aria-busy={load.state === 'loading' || undefined}>
    <header className="ov-card__head"><h3 id="ov-changes-title" className="ov-card__title"><Icon name="swap" />O que mudou</h3></header>
    {body}
  </section>
}

function Comparison({ data, accountId, onNavigate }: { data: MonthChanges; accountId: string | null; onNavigate: Go }) {
  const previousMonth = monthName(data.previousCompetence)
  if (data.state === 'Unavailable') return <p className="ov-empty">Não há lançamentos em {previousMonth} para comparar.</p>
  const open = (change: MonthChange, competence: string) => change.kind === 'Uncategorized'
    ? onNavigate('automation', { automationTab: 'automations', review: { kind: 'category', ...monthRange(competence) } })
    : onNavigate('transactions', { transactions: { ...monthRange(competence), accountId, type: 'Expense', categoryId: change.categoryId ?? undefined } })
  const itemsIntro = (through: string) => data.wholeMonths ? undefined : `Lista do mês inteiro; a comparação considera até ${dayMonth(through)}.`
  const notes = data.reasons.map(reason => reasonText[reason]).filter(Boolean)
  return <>
    <p className="ov-meta">{data.wholeMonths ? `${monthName(data.competence)} inteiro comparado com ${previousMonth} inteiro`
      : `${dayMonth(data.from)} a ${dayMonth(data.through)} comparado com ${dayMonth(data.previousFrom)} a ${dayMonth(data.previousThrough)}`}</p>
    {data.changes.length === 0 ? <p>Nada relevante mudou: nenhuma variação passou de R$ 50,00 e 10%.</p> : <ul className="ov-changes__list">
      {data.changes.map(change => <li key={`${change.kind}:${change.categoryId ?? change.name}`}>
        <p><strong>{label(change)}</strong></p>
        <p className="ov-meta">De {money(change.previous)} para {money(change.current)}. {causeText(change, previousMonth)}</p>
        <p className="ov-changes__links">
          {/* A receita inclui o repasse da PJ, que em Lançamentos é transferência: a janela de itens lista os dois e confere a soma. */}
          {change.kind === 'Income' ? <>
            <IndicatorItems code="IncomeRealized" label={`Receitas de ${monthName(data.competence)}`} text="Ver receitas" competence={data.competence} intro={itemsIntro(data.through)} />
            <IndicatorItems code="IncomeRealized" label={`Receitas de ${previousMonth}`} text={`Ver ${previousMonth}`} competence={data.previousCompetence} intro={itemsIntro(data.previousThrough)} />
          </> : change.kind === 'Uncategorized' ? <button type="button" className="ov-link ov-link--action" onClick={() => open(change, data.competence)}>Classificar gastos ›</button> : <>
            <button type="button" className="ov-link ov-link--action" aria-label={`Ver lançamentos de ${change.name} em ${monthName(data.competence)}`} onClick={() => open(change, data.competence)}>Ver lançamentos ›</button>
            <button type="button" className="ov-link ov-link--action" aria-label={`Ver lançamentos de ${change.name} em ${previousMonth}`} onClick={() => open(change, data.previousCompetence)}>Ver {previousMonth} ›</button>
          </>}
        </p>
      </li>)}
    </ul>}
    {data.dateShifts.length > 0 && <div className="ov-changes__shifts"><p className="ov-meta">Só mudou a data, fora da comparação:</p>
      <ul>{data.dateShifts.map(shift => <li key={`${shift.side}:${shift.description}:${shift.amount}`} className="ov-meta">{shiftText(shift, data, previousMonth)}</li>)}</ul></div>}
    {notes.length > 0 && <p className="ov-meta ov-changes__partial">Comparação parcial: {notes.join('; ')}.</p>}
  </>
}
