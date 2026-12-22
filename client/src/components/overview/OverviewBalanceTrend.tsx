import { useCallback, useMemo, useState, type PointerEvent } from 'react'
import { getFinancialCalendarBalances, type FinancialCalendarBalanceDay } from '../../api/financialCalendar'
import type { FinancialDecision } from '../../api/overview'
import { endOfMonth, todayInSaoPaulo } from '../../dates'
import { formatDate } from '../../money'
import { FinancialAmount } from '../FinancialAmount'
import { Icon } from '../Icon'
import { OperationalError } from '../OperationalFeedback'
import type { ResultBlock } from './OverviewResult'
import { LoadingNote, Skeleton, TextReserve } from './OverviewSkeleton'
import { balanceTrend, nearestPoint, type BalanceTrend, type TrendPoint } from './balanceTrend'
import { dayMonth, money, monthTitle, unavailableBalanceReasons } from './overviewText'
import { useLoad } from './useLoad'

/**
 * Evolução do saldo no mês, dia a dia: a mesma série diária da Agenda (servidor), realizada em linha cheia e projetada em linha tracejada, com a faixa abaixo de zero sombreada.
 * O ponto de hoje é o fechamento do dia (inclui o que ainda vence hoje), por isso pode diferir do saldo informado pelo banco. Todos os dias ficam também em tabela.
 */
export function OverviewBalanceTrend({ workspaceId, competence, accountId, refreshKey, decision, block, wide, minimumAbove }: {
  workspaceId: string; competence: string; accountId: string | null; refreshKey: number; decision: FinancialDecision | null; block: ResultBlock; wide: boolean; /** O menor saldo da conta já está na Situação do mês. */ minimumAbove: boolean
}) {
  const ready = !block.loading && !block.error // a conta efetiva do recorte vem da Visão Geral
  const { load, retry } = useLoad(`${workspaceId}|${competence}|${accountId ?? 'all'}|${refreshKey}`,
    useCallback((signal: AbortSignal) => getFinancialCalendarBalances(workspaceId, `${competence}-01`, endOfMonth(`${competence}-01`), accountId ?? undefined, signal), [workspaceId, competence, accountId]), ready)
  const balance = ready && load.state === 'loaded' ? load.data : null
  const trend = useMemo(() => balance ? balanceTrend(balance, todayInSaoPaulo()) : null, [balance])
  const loading = block.loading || (ready && load.state === 'loading')
  return <section className={`ov-card ov-trend${wide ? ' ov-trend--wide' : ''}`} aria-labelledby="ov-trend-title" aria-busy={loading || undefined}>
    <header className="ov-card__head">
      <h3 id="ov-trend-title" className="ov-card__title"><Icon name="trend" />Evolução do saldo</h3>
      {trend && <ul className="ov-legend" aria-label="Legenda">
        {trend.realized.length > 0 && <li><i className="ov-legend__realized" />Realizado</li>}
        {trend.projected.length > 0 && <li><i className="ov-legend__projected" />Projetado</li>}
        {trend.belowFrom !== null && <li><i className="ov-legend__below" />Abaixo de zero</li>}
      </ul>}
    </header>
    {loading ? <><LoadingNote>Carregando a evolução do saldo</LoadingNote><TrendReserve minimum={!minimumAbove && competence >= todayInSaoPaulo().slice(0, 7)} /></>
      : block.error ? <p className="ov-empty">Indisponível enquanto o resumo do mês não carrega.</p>
        : load.state === 'error' ? <OperationalError error={load.error} onRetry={retry} retryLabel="Recarregar a evolução do saldo" />
          : trend && balance ? <><TrendChart trend={trend} competence={competence} />{closesDifferently(trend, decision) && <p className="ov-meta">O ponto de hoje já considera o que está vencido e o que vence hoje; por isso difere do saldo no banco.</p>}<DayTable days={balance.days} /></>
            : <p className="ov-empty">{unavailableBalanceReasons[balance?.unavailableReason ?? ''] ?? 'Não foi possível calcular o saldo diário deste mês.'}</p>}
    {!loading && !minimumAbove && decision && decision.context.period !== 'Closed' && decision.coverage.minimumBalance !== null && <article className="ov-trend__minimum" aria-label="Menor saldo do mês">
      <span className="ov-muted">Menor saldo previsto</span> <FinancialAmount as="strong" value={decision.coverage.minimumBalance} /> <span className="ov-muted">{minimumWhen(decision)}</span>
    </article>}
  </section>
}

/** O ponto de hoje e o saldo do banco respondem perguntas diferentes: a explicação só aparece quando os dois valores diferem. */
function closesDifferently(trend: BalanceTrend, decision: FinancialDecision | null): boolean {
  const bank = decision?.context.period === 'Current' ? decision.context.bankBalance : null
  const today = trend.points.find(point => point.day.date === todayInSaoPaulo())
  return bank !== null && today !== undefined && today.day.closingBalance !== bank
}

/** Mesma estrutura do gráfico carregado (área, eixo, tabela recolhida e menor saldo), para o que vem embaixo não descer quando os dados chegam. `minimum`: mês encerrado não mostra o menor saldo. */
const TrendReserve = ({ minimum }: { minimum: boolean }) => <>
  <div className="ov-trend__chart" aria-hidden="true"><div className="ov-trend__plot"><Skeleton width="100%" height="100%" /></div><div className="ov-trend__axis" /></div>
  <div className="ov-trend__details-reserve" aria-hidden="true"><Skeleton width="8rem" height=".8rem" /></div>
  {minimum && <div className="ov-trend__minimum"><TextReserve like="Menor saldo previsto R$\u00a000.000,00 em 00/00/0000" /></div>}
</>

/** Dia do menor saldo: só faz sentido numa conta; no consolidado cada conta tem o seu. */
const minimumWhen = ({ coverage: { accounts } }: FinancialDecision) => accounts.length > 1 ? 'no conjunto das contas' : accounts[0]?.minimumDate ? `em ${formatDate(accounts[0].minimumDate)}` : ''

const pathOf = (points: TrendPoint[]) => points.map(point => `${point.x},${point.y}`).join(' ')
const anchor = (x: number) => x < 12 ? 'start' : x > 88 ? 'end' : 'middle'

function TrendChart({ trend, competence }: { trend: BalanceTrend; competence: string }) {
  const [active, setActive] = useState<TrendPoint | null>(null)
  const today = todayInSaoPaulo()
  const point = (event: PointerEvent<HTMLDivElement>) => {
    const box = event.currentTarget.getBoundingClientRect()
    if (box.width > 0) setActive(nearestPoint(trend.points, (event.clientX - box.left) * 100 / box.width))
  }
  const first = trend.points[0], last = trend.points[trend.points.length - 1]
  const current = trend.points.find(item => item.day.date === today)
  const summary = `Saldo diário de ${monthTitle(competence)}. ${trend.labels.map(label => `${label.kind === 'today' ? 'Hoje, fim do dia' : label.kind === 'minimum' ? `Menor saldo previsto, ${formatDate(label.point.day.date)}` : formatDate(label.point.day.date)}: ${money(label.point.day.closingBalance)}`).join('; ')}.`
  return <div className="ov-trend__chart" role="img" aria-label={summary}>
    <div className="ov-trend__plot" aria-hidden="true" onPointerMove={point} onPointerDown={point} onPointerLeave={() => setActive(null)}>
      <svg viewBox="0 0 100 100" preserveAspectRatio="none">
        {trend.belowFrom !== null && <rect className="ov-trend__below" x="0" width="100" y={trend.belowFrom} height={100 - trend.belowFrom} />}
        {trend.belowFrom !== null && trend.belowFrom > 0 && <line className="ov-trend__zero" x1="0" x2="100" y1={trend.belowFrom} y2={trend.belowFrom} />}
        {current && <line className="ov-trend__today" x1={current.x} x2={current.x} y1="0" y2="100" />}
        <polyline className="ov-trend__line" points={pathOf(trend.realized)} />
        <polyline className="ov-trend__line ov-trend__line--projected" points={pathOf(trend.projected)} />
        {active && <line className="ov-trend__cursor" x1={active.x} x2={active.x} y1="0" y2="100" />}
      </svg>
      {trend.labels.map(label => <span key={label.kind}>
        <i className={`ov-trend__dot${label.kind === 'today' ? ' ov-trend__dot--today' : ''}`} style={{ left: `${label.point.x}%`, top: `${label.point.y}%` }} />
        {!active && <span className={`ov-trend__label ov-trend__label--${label.side} ov-trend__label--${anchor(label.point.x)}`} style={{ left: `${label.point.x}%`, top: `${label.point.y}%` }}>{money(label.point.day.closingBalance)}</span>}
      </span>)}
      {active && <>
        <i className="ov-trend__dot" style={{ left: `${active.x}%`, top: `${active.y}%` }} />
        <span className={`ov-trend__tip ov-trend__tip--${active.x > 50 ? 'end' : 'start'}`} style={{ left: `${active.x}%` }}>
          <strong>{money(active.day.closingBalance)}</strong>
          <small>{dayMonth(active.day.date)} · {active.day.date === today ? 'hoje, fim do dia' : active.day.kind === 'Realized' ? 'realizado' : 'projetado'}</small>
        </span>
      </>}
    </div>
    <div className="ov-trend__axis" aria-hidden="true">
      <span className="ov-trend__tick--start" style={{ left: 0 }}>{dayMonth(first.day.date)}</span>
      {current && current.x > 30 && current.x < 70 && <span className="ov-trend__tick--middle" style={{ left: `${current.x}%` }}>Hoje, fim do dia</span>}
      {last !== first && <span className="ov-trend__tick--end" style={{ left: '100%' }}>{dayMonth(last.day.date)}</span>}
    </div>
  </div>
}

function DayTable({ days }: { days: FinancialCalendarBalanceDay[] }) {
  return <details className="ov-details"><summary>Ver saldo por dia</summary>
    <p className="ov-meta">Fechamento de cada dia pelos lançamentos e pela Agenda. O de hoje já inclui o que ainda vence hoje, por isso pode diferir do saldo do banco.</p>
    <div className="ov-table-wrap" tabIndex={0} role="region" aria-label="Saldo por dia"><table className="ov-table">
      <thead><tr><th scope="col">Dia</th><th scope="col">Situação</th><th scope="col">Saldo no fim do dia</th></tr></thead>
      <tbody>{days.map(day => <tr key={day.date}><th scope="row">{formatDate(day.date)}</th><td>{day.kind === 'Realized' ? 'Realizado' : 'Projetado'}</td><td>{money(day.closingBalance)}</td></tr>)}</tbody>
    </table></div>
  </details>
}
