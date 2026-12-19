import type { DashboardOverview, FinancialDecision } from '../../api/overview'
import { formatDate } from '../../money'
import type { Go } from './Overview'
import { caveat, missingRateText, overdraftCostDetail, verdictText } from './decisionText'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { isPositiveAmount, money, recoveryPendingText } from './overviewText'
import { OutlookPremises } from './OutlookPremises'
import { exitSentence } from './outlookText'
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
    if (recovery.state === 'Pending') return `A meta de recuperação do cheque especial ainda não pôde ser calculada: ${(recovery.reason && recoveryPendingText[recovery.reason]) || 'faltam dados'}.`
    return recovery.state === 'NotRegistered' ? 'Falta registrar a meta de recuperação do cheque especial.' : 'A meta de recuperação do cheque especial não está disponível.'
  }
  if (code) return marginReasons[code] ?? caveat(code)
  return 'Exige o saldo de hoje conferido com o banco.'
}

const tone: Record<string, string> = { Covered: 'ov-positive', CoveredWithCredit: 'ov-warning', Insufficient: 'ov-negative', Unavailable: '' }

/** Linhas de texto de cada dado do bloco pronto no celular (menor saldo, cheque especial, custo, disponibilidade): no meio-termo entre a conta no azul e a que usa o limite. */
const loadingLines = [1, 2, 2, 2]

/** Esqueleto com a composição do bloco pronto: sem reservar essa altura, a resposta empurrava "Próximas ações" para fora do lugar quando a pessoa já podia tocar nelas. */
const TodaySkeleton = () => <div className="ov-today__loading" aria-hidden="true">
  <div className="ov-today__verdict"><Skeleton width="min(16rem, 90%)" height=".95rem" /><Skeleton width="80%" height=".9rem" /></div>
  <div className="ov-today__facts">{loadingLines.map((lines, row) => <div key={row}>
    <Skeleton width="45%" height=".65rem" />
    {Array.from({ length: lines }, (_, line) => <Skeleton key={line} width={line === lines - 1 ? '60%' : '95%'} height=".9rem" />)}
  </div>)}</div>
  <div className="ov-today__shortcuts"><Skeleton width="70%" height=".9rem" /></div>
</div>

/**
 * FINUX-35: o que decidir hoje, numa altura de tela do celular. Só lê o que o servidor já calculou (veredito, cobertura, recuperação, disponibilidade segura)
 * e a projeção mensal já carregada para a saída do cheque especial. O detalhe fica em "Análise do mês" e nas telas de Agenda, Orçamento e Planejamento.
 */
export function OverviewToday({ data, loading, outlook, competence, onNavigate }: {
  data: DashboardOverview | null; loading: boolean; outlook: OutlookLoad; competence: string; onNavigate: Go
}) {
  const decision = data?.decision ?? null
  const current = decision ? decision.context.period === 'Current' : true
  const heading = current ? 'Hoje' : 'Situação do mês'
  const accountId = data?.scopeAccountId ?? null
  const shortcuts = <nav className="ov-today__shortcuts" aria-label="Atalhos de decisão">
    <button type="button" className="ov-link" onClick={() => onNavigate('calendar', { month: competence, calendarAccount: accountId ?? 'todas' })}>Agenda ›</button>
    <button type="button" className="ov-link" onClick={() => onNavigate('budgets', { competence })}>Orçamento ›</button>
    <button type="button" className="ov-link" onClick={() => onNavigate('planning', { planningTab: 'scenarios', competence })}>Simular ›</button>
  </nav>

  if (!decision) return <section className="ov-card ov-today" aria-labelledby="ov-today-title" aria-busy={loading || undefined}>
    <h3 id="ov-today-title" className="ov-card__title">{heading}</h3>
    {loading ? <><LoadingNote>Carregando a situação do mês</LoadingNote><TodaySkeleton /></>
      : <p className="ov-today__label">Dados insuficientes</p>}
    {!loading && shortcuts}
  </section>

  const verdict = decision.verdict ?? null
  const consolidated = (data?.scopeKind ?? decision.context.scopeKind) === 'all'
  const said = verdict ? verdictText(verdict, consolidated) : null
  const minimum = verdict?.minimumBalance ?? decision.coverage.minimumBalance
  const minimumDate = verdict?.minimumDate ?? null
  // Cheque especial em uso hoje ou no fechamento: mostra o caminho até a saída; sem uso, o saldo de hoje e o do fechamento.
  const usedToday = decision.context.overdraftUsed
  const usedAtClosing = decision.recovery.expectedClosingUsed
  const inOverdraft = isPositiveAmount(usedToday) || isPositiveAmount(usedAtClosing)
  const exit = outlook.state === 'ready'
    ? exitSentence(outlook.outlook)
    : outlook.state === 'none' && decision.recovery.projectedExitDate ? `saída prevista em ${formatDate(decision.recovery.projectedExitDate)}, só com o já conhecido` : null
  const cost = decision.overdraftCost ?? null
  const own = decision.safeMargin.ownFundsAmount ?? null
  const now = current ? ' hoje → ' : ' na referência → '

  return <section className="ov-card ov-today" aria-labelledby="ov-today-title">
    <h3 id="ov-today-title" className="ov-card__title">{heading}</h3>
    <div className="ov-today__verdict">
      <p className={`ov-today__label ${verdict ? tone[verdict.state] ?? '' : ''}`}>{said?.label ?? 'Dados insuficientes'}
        {verdict?.quality === 'Preliminary' && <span className="ov-tag ov-tag--warning ov-today__quality">Preliminar</span>}</p>
      {said && <p className="ov-today__title">{said.title}</p>}
      {said?.withoutInferred && <p className="ov-meta">{said.withoutInferred}</p>}
    </div>
    <dl className="ov-today__facts">
      <div><dt>Menor saldo previsto</dt>
        <dd><span className={`ov-mono ${minimum && minimum.startsWith('-') ? 'ov-negative' : ''}`}>{money(minimum)}</span>
          {minimumDate && <span className="ov-meta"> em {formatDate(minimumDate)}</span>}
          {consolidated && verdict?.accountName && <span className="ov-meta"> · {verdict.accountName}</span>}</dd></div>
      {inOverdraft
        ? <div><dt>Cheque especial</dt>
          <dd><span className="ov-mono">{money(usedToday)}</span><span className="ov-meta">{now}</span><span className="ov-mono">{money(usedAtClosing)}</span><span className="ov-meta"> no fechamento</span>
            {exit && <span className="ov-meta"> · {exit}</span>}
            {outlook.state === 'ready' && <OutlookPremises outlook={outlook.outlook} />}</dd></div>
        : <div><dt>Saldo</dt>
          <dd><span className="ov-mono">{money(decision.context.bankBalance)}</span><span className="ov-meta">{now}</span><span className="ov-mono">{money(decision.coverage.projectedClosing)}</span><span className="ov-meta"> no fechamento</span></dd></div>}
      {cost && <div><dt>Custo do cheque especial no mês</dt>
        <dd>{cost.total !== null ? <><span className="ov-mono">{money(cost.total)}</span><span className="ov-meta"> em juros e IOF · {overdraftCostDetail(cost)}</span></>
          : <><span>Não estimado</span><span className="ov-meta"> · {missingRateText(cost)}</span></>}</dd></div>}
      <div><dt>Disponível para gastar à vista</dt>
        <dd>{own !== null ? <span className="ov-mono">{money(own)}</span> : <><span>Indisponível</span><span className="ov-meta"> · {availabilityReason(decision)}</span></>}</dd></div>
    </dl>
    {shortcuts}
  </section>
}
