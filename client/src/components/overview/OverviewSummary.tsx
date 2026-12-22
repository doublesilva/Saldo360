import type { ReactNode } from 'react'
import type { FinancialDecision, MonthlyResult } from '../../api/overview'
import type { PlanActualDashboard } from '../../api/planActual'
import { addCalendarMonths, endOfMonth } from '../../dates'
import { formatDate } from '../../money'
import { FinancialAmount } from '../FinancialAmount'
import { Icon, type IconName } from '../Icon'
import { OperationalError } from '../OperationalFeedback'
import { IndicatorItems } from './IndicatorItems'
import { indicatorIntro } from './indicatorIntro'
import type { ResultBlock } from './OverviewResult'
import { LoadingNote, TextReserve } from './OverviewSkeleton'
import { explainReasons } from '../dataQualityText'
import { dayTime, isPositiveAmount, money, monthName, periodRange } from './overviewText'

/**
 * Topo da Visão Geral: quanto tenho, como termino o mês e se estou melhorando. Três números do mesmo tamanho, cada um com uma linha curta; todos vêm do servidor. Mês futuro: o primeiro é o
 * saldo com que o mês começa. Mês encerrado: abertura, fechamento e resultado realizado (o saldo do banco é de hoje e não descreve o mês).
 * FINUX-10/21: o resultado daqui é o de CAIXA (entradas menos saídas) e diz o período; o saldo projetado é o bancário, com a data. O resultado orçamentário fica no card ao lado.
 */
export function OverviewSummary({ competence, kind, result, decision, plan, planLoading, block }: {
  competence: string; kind: PeriodKind; result: MonthlyResult | null; decision: FinancialDecision | null; plan: PlanActualDashboard | null; planLoading: boolean; block: ResultBlock
}) {
  const past = kind === 'Past'
  const opening = plan?.situation.projectedOpening ?? null
  const closing = plan?.situation.projectedClosing ?? null
  const bank = decision?.context.bankBalance ?? null
  const loading = block.loading
  const balanceLoading = loading || planLoading
  const outcome = (past ? result?.result.realized : result?.result.projected) ?? null
  return <section className="ov-kpis" aria-labelledby="ov-summary-title" aria-busy={loading || undefined}>
    <h3 id="ov-summary-title" className="visually-hidden">Resumo do mês</h3>
    {block.error ? <div className="ov-card ov-kpis__error"><OperationalError error={block.error} onRetry={block.retry} retryLabel="Recarregar o resumo" /></div> : <>
      {kind === 'Current'
        ? <Figure icon="coin" label="Saldo atual" loading={loading} value={bank} caption={bankCaption(decision)} />
        : <Figure icon="coin" label={past ? 'Saldo de abertura' : `Saldo projetado no fim de ${monthName(competence, -1)}`} loading={balanceLoading} value={opening}
          caption={opening === null ? 'Ainda não é possível calcular' : past ? `Em ${formatDate(`${competence}-01`)} · calculado pelos lançamentos`
            : `Em ${formatDate(endOfMonth(`${addCalendarMonths(`${competence}-01`, -1)}`))} · saldo com que ${monthName(competence)} começa`} />}
      <Figure icon="bars" label={past ? 'Saldo no fechamento' : 'Saldo bancário projetado'} loading={balanceLoading} value={closing} items="ProjectedClosing"
        caption={closing === null ? explainReasons(plan?.situation.reasons ?? [])[0] ?? 'Ainda não é possível calcular' : `Em ${formatDate(endOfMonth(`${competence}-01`))}${past ? ' · calculado pelos lançamentos' : ''}`} />
      <Figure icon="target" label={past ? 'Resultado de caixa do mês' : 'Resultado de caixa projetado'} loading={loading} value={outcome} signed items="CashResult" reserve={`${periodRange(competence)} · saldo inicial de -R$\u00a000.000,00`}
        caption={outcome === null ? 'Ainda não é possível calcular' : <>{periodRange(competence)} · {opening !== null && !balanceLoading
          ? <>saldo inicial de <span className="ov-nowrap">{money(opening)}</span></> : 'entradas menos saídas de caixa'}</>} />
    </>}
  </section>
}

export type PeriodKind = 'Past' | 'Current' | 'Future'

function bankCaption(decision: FinancialDecision | null): string {
  const context = decision?.context
  if (!context || context.bankBalance === null) return 'O banco ainda não informou o saldo'
  const at = context.bankObservedAt ? dayTime(context.bankObservedAt) : null
  return at ? `No banco, ${at}` : context.bankPositionDate ? `No banco, em ${formatDate(context.bankPositionDate)}` : 'Data da posição indisponível'
}

/** `reserve`: modelo do texto de apoio, para o cartão já nascer com a altura final (no resultado de caixa ele ocupa uma a três linhas, conforme a largura). */
function Figure({ icon, label, value, caption, loading, reserve = 'Em 00/00/0000', signed = false, items }: { icon: IconName; label: string; value: string | null; caption: ReactNode; loading: boolean; reserve?: string; signed?: boolean; items?: string }) {
  return <article className="ov-card ov-kpi-card" aria-label={label}>
    <span className="ov-kpi-card__icon"><Icon name={icon} /></span>
    <div className="ov-kpi-card__body">
      <h4 className="ov-label">{label}</h4>
      {loading ? <><LoadingNote>{`Carregando ${label.toLowerCase()}`}</LoadingNote><TextReserve className="ov-kpi-card__value" like="R$\u00a000.000,00" /><TextReserve className="ov-meta" like={reserve} /></> : <>
        <FinancialAmount className="ov-kpi-card__value" value={value} tone={signed && isPositiveAmount(value) ? 'income' : undefined} signed={signed} />
        <p className="ov-meta">{caption}</p>
        {items && value !== null && <IndicatorItems code={items} label={label} intro={indicatorIntro[items]} />}
      </>}
    </div>
  </article>
}
