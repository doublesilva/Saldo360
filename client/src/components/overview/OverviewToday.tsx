import type { ReactNode } from 'react'
import { Tag } from '../ui/Tag'
import type { DashboardOverview, FinancialDecision } from '../../api/overview'
import type { OverdraftScenario } from '../../api/monthlyPlan'
import { Icon } from '../Icon'
import type { Go } from './Overview'
import { caveat, missingRateText, overdraftCostDetail, verdictText } from './decisionText'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { isPositiveAmount, money, monthTitle, recoveryPendingText } from './overviewText'
import { OutlookPremises } from './OutlookPremises'
import type { OutlookLoad } from './useOverdraftOutlook'

/** Motivo curto de a disponibilidade segura não ter valor: o código do servidor, na linguagem da tela. */
const marginReasons: Record<string, string> = {
  ConsolidatedScope: 'Calculada por conta: escolha uma conta para ver.',
  CompetenceNotCurrent: 'Calculada só para o mês atual.',
  OpeningBalanceMissing: 'Falta o saldo inicial da conta.',
  BalanceUnavailable: 'O saldo projetado não pôde ser calculado.',
}
function availabilityReason(decision: FinancialDecision): string {
  const code = decision.safeMargin.reasons[0]
  // Sem meta de recuperação: pendente (o servidor ainda não pôde calculá-la, e diz por quê) não é o mesmo que nunca registrada.
  if (code === 'RecoveryTargetUnavailable') {
    const recovery = decision.recovery
    if (recovery.state === 'Pending' && recovery.reason === 'CardCoverageIncomplete') return 'Algumas faturas ainda são estimadas ou aguardam fechamento.'
    if (recovery.state === 'Pending') return `A meta de recuperação do cheque especial ainda não pôde ser calculada: ${(recovery.reason && recoveryPendingText[recovery.reason]) || 'faltam dados'}.`
    return recovery.state === 'NotRegistered' ? 'Falta registrar a meta de recuperação do cheque especial.' : 'A meta de recuperação do cheque especial não está disponível.'
  }
  if (code) return marginReasons[code] ?? caveat(code)
  return 'Exige o saldo de hoje conferido com o banco.'
}

const tone: Record<string, string> = { Covered: 'ov-positive', CoveredWithCredit: 'ov-warning', Insufficient: 'ov-negative', Unavailable: '' }

const months = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez']
/** "24 dez 2026": curta o bastante para ficar ao lado do valor no celular. */
const shortDate = (isoDate: string) => { const [year, month, day] = isoDate.split('-'); return `${day} ${months[Number(month) - 1]} ${year}` }
const sentence = (text: string | null) => text ? text.charAt(0).toUpperCase() + text.slice(1) : null

/** Linhas de cada parte do bloco pronto (menor saldo, uso do cheque especial, saída, disponibilidade): quem abre o "Hoje" antes da resposta não vê a tela saltar. */
const loadingLines = [2, 3, 3, 3]
const TodaySkeleton = () => <div className="ov-today__loading" aria-hidden="true">
  {loadingLines.map((lines, part) => <div key={part} className="ov-today__part">
    {Array.from({ length: lines }, (_, line) => <Skeleton key={line} width={line === lines - 1 ? '60%' : '95%'} height="1.1rem" />)}
  </div>)}
</div>

/** Dois valores em sequência: de hoje para o fechamento. */
const Path = ({ from, fromLabel, to }: { from?: string | null; fromLabel: string; to?: string | null }) => <div className="ov-today__path">
  <dl><dt>{fromLabel}</dt><dd>{money(from)}</dd></dl>
  <Icon name="arrow" />
  <dl><dt>No fechamento</dt><dd>{money(to)}</dd></dl>
</div>

const Row = ({ label, note, children }: { label: string; note?: string | null; children: ReactNode }) => <div className="ov-today__row">
  <dt>{label}{note && <small>{note}</small>}</dt><dd>{children}</dd>
</div>

/**
 * FINUX-35: o "Hoje" do celular. Recolhido é uma linha com o veredito, porque a análise do mês é a visão padrão e o risco não pode depender de abrir o bloco.
 * Aberto, responde o que decidir hoje. Só lê o que o servidor já calculou; o detalhe fica na análise do mês e nas telas de Agenda, Orçamento e Planejamento.
 */
export function OverviewToday({ data, loading, outlook, competence, onNavigate }: {
  data: DashboardOverview | null; loading: boolean; outlook: OutlookLoad; competence: string; onNavigate: Go
}) {
  const decision = data?.decision ?? null
  const verdict = decision?.verdict ?? null
  const current = !decision || decision.context.period === 'Current'
  const consolidated = (data?.scopeKind ?? decision?.context.scopeKind) === 'all'
  const said = verdict ? verdictText(verdict, consolidated) : null
  const label = said?.label ?? (loading && !decision ? 'Carregando…' : 'Dados insuficientes')
  const color = verdict ? tone[verdict.state] ?? '' : ''

  return <section className="ov-card ov-today" aria-labelledby="ov-today-title" aria-busy={(loading && !decision) || undefined}>
    <details>
      <summary>
        <h3 id="ov-today-title" className="ov-card__title">{current ? 'Hoje' : 'Situação do mês'}</h3>
        <span className={`ov-today__brief ${color}`}>{label}</span>
        {verdict?.quality === 'Preliminary' && <Tag tone="warning">Preliminar</Tag>}
        <Icon name="chevron" />
      </summary>
      <div className="ov-today__body">
        {decision && <>
          <div className="ov-today__part">
            <p className={`ov-today__label ${color}`}>{verdict && verdict.state !== 'Covered' && verdict.state !== 'Unavailable' && <Icon name="alert" />}{label}</p>
            {said && <p>{said.title}</p>}
            {said?.withoutInferred && <p className="ov-meta">{said.withoutInferred}</p>}
            <MinimumBalance decision={decision} consolidated={consolidated} />
          </div>
          <TodayFacts decision={decision} outlook={outlook} nowLabel={current ? 'Hoje' : 'Na referência'} />
        </>}
        {!decision && loading && <><LoadingNote>Carregando a situação do mês</LoadingNote><TodaySkeleton /></>}
        {!decision && !loading && <p className="ov-today__label">Dados insuficientes</p>}
        {(decision || !loading) && <nav className="ov-today__shortcuts" aria-label="Atalhos de decisão">
          <button type="button" className="ov-link" onClick={() => onNavigate('calendar', { month: competence, calendarAccount: data?.scopeAccountId ?? 'todas' })}>Agenda ›</button>
          <button type="button" className="ov-link" onClick={() => onNavigate('budgets', { competence })}>Orçamento ›</button>
          <button type="button" className="button--primary" onClick={() => onNavigate('planning', { planningTab: 'scenarios', competence })}>Simular<Icon name="arrow" /></button>
        </nav>}
      </div>
    </details>
  </section>
}

function MinimumBalance({ decision, consolidated }: { decision: FinancialDecision; consolidated: boolean }) {
  const verdict = decision.verdict ?? null
  const minimum = verdict?.minimumBalance ?? decision.coverage.minimumBalance
  return <dl className="ov-today__minimum">
    <dt>Menor saldo previsto</dt>
    <dd><span className={`ov-today__value ${minimum?.startsWith('-') ? 'ov-negative' : ''}`}>{money(minimum)}</span>
      {verdict?.minimumDate && <span className="ov-today__date"><Icon name="calendar" />{shortDate(verdict.minimumDate)}</span>}</dd>
    {consolidated && verdict?.accountName && <dd className="ov-meta">{verdict.accountName}</dd>}
  </dl>
}

/** Cheque especial em uso hoje ou no fechamento: uso, custo e saída; sem uso, o saldo de hoje e o do fechamento. */
function TodayFacts({ decision, outlook, nowLabel }: { decision: FinancialDecision; outlook: OutlookLoad; nowLabel: string }) {
  const usedToday = decision.context.overdraftUsed
  const usedAtClosing = decision.recovery.expectedClosingUsed
  const inOverdraft = isPositiveAmount(usedToday) || isPositiveAmount(usedAtClosing)
  const cost = decision.overdraftCost ?? null
  const own = decision.safeMargin.ownFundsAmount ?? null
  return <>
    <div className="ov-today__part">
      <h4>{inOverdraft ? 'Uso do cheque especial' : 'Saldo'}</h4>
      {inOverdraft ? <Path from={usedToday} fromLabel={nowLabel} to={usedAtClosing} /> : <Path from={decision.context.bankBalance} fromLabel={nowLabel} to={decision.coverage.projectedClosing} />}
    </div>
    {cost && <dl className="ov-today__part">
      <Row label="Juros e IOF no mês" note={cost.total !== null ? sentence(overdraftCostDetail(cost)) : missingRateText(cost)}>{cost.total !== null ? money(cost.total) : 'Não estimado'}</Row>
    </dl>}
    {inOverdraft && <OverdraftExit outlook={outlook} knownExitDate={decision.recovery.projectedExitDate} />}
    <div className="ov-today__available">
      <Icon name="wallet" />
      <dl><dt>Disponível para gastar à vista</dt><dd className="ov-today__value">{own !== null ? money(own) : 'Indisponível'}</dd></dl>
      {own === null && <p className="ov-meta">{availabilityReason(decision)}</p>}
    </div>
  </>
}

/** Os dois cenários lado a lado: uma data só esconderia que gastar até as metas pode adiar a saída. */
function OverdraftExit({ outlook, knownExitDate }: { outlook: OutlookLoad; knownExitDate?: string | null }) {
  if (outlook.state === 'none' && !knownExitDate) return null
  const ready = outlook.state === 'ready' ? outlook.outlook : null
  const when = (scenario: OverdraftScenario, horizon: number) => scenario.exitMonth
    ? <span className="ov-positive">{monthTitle(scenario.exitMonth)}</span> : <span className="ov-warning">Sem saída em {horizon} meses</span>
  return <div className="ov-today__part">
    <h4><Icon name="trend" />Saída do cheque especial</h4>
    {outlook.state === 'loading' && <><LoadingNote>Carregando a saída do cheque especial</LoadingNote><Skeleton width="95%" height="1.1rem" /><Skeleton width="95%" height="1.1rem" /></>}
    {outlook.state !== 'loading' && <dl>
      <Row label="Projeção atual" note="Só com o já conhecido">{ready ? when(ready.known, ready.horizonMonths) : knownExitDate && <span className="ov-positive">{shortDate(knownExitDate)}</span>}</Row>
      {ready?.targets && <Row label="Se gastar até as metas">{when(ready.targets, ready.horizonMonths)}</Row>}
    </dl>}
    {ready && <OutlookPremises outlook={ready} label="Como calculamos" />}
  </div>
}
