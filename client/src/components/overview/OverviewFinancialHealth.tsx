import { useCallback } from 'react'
import { getNetWorthSummary } from '../../api/netWorth'
import type { DashboardOverview } from '../../api/overview'
import { formatDate } from '../../money'
import { IndicatorItems } from './IndicatorItems'
import { indicatorIntro } from './indicatorIntro'
import type { Go } from './Overview'
import { FinancialAmount } from '../FinancialAmount'
import { SourceLine } from './OverviewProvenance'
import { money, shortMonth } from './overviewText'
import { useLoad } from './useLoad'
import { MissingRateNote } from './MissingRateNote'
import { overdraftCostDetail, verdictText } from './decisionText'
import { FinancialPosition } from '../FinancialPosition'
import { balanceReason, essentialReason, liquidityReason, overdraftReason, commitmentCaveatsOf, commitmentReason } from './healthReasons'

/** Meses com uma casa, já arredondados para baixo pelo servidor. */
const coverageText = (months: string | null) => months === null ? 'Indisponível' : `${months.replace('.', ',')} ${months === '1.0' ? 'mês' : 'meses'}`

/** `shownAbove`: o veredito, o menor saldo, o disponível e o custo do cheque especial já estão no topo da página; aqui ficam só a base e os detalhes. */
export function OverviewFinancialHealth({ workspaceId, opened, data, shownAbove, onNavigate }: { workspaceId: string; opened: boolean; data: DashboardOverview; shownAbove: boolean; onNavigate: Go }) {
  const decision = data.decision ?? null
  const essentials = data.essentials
  const coverage = decision?.coverage
  const recovery = decision?.recovery
  const cost = decision?.overdraftCost ?? null
  const debtPayments = decision?.commitments.byNature.find(line => line.nature === 'Debts')
  const accountId = data.scopeAccountId
  const reserve = data.goals.emergencyFund
  const balanceIsCurrent = decision?.context.period === 'Current' && decision.context.bankPositionDate === decision.context.referenceDate
  const owned = balanceIsCurrent ? decision.context.bankBalance : null
  // FINUX-34: o rótulo e a explicação vêm do veredito do servidor (sem veredito, nada é concluído aqui).
  const verdict = decision?.verdict ?? null
  const said = verdict ? verdictText(verdict, data.scopeKind === 'all') : null
  const scope = data.scopeKind === 'all' || !data.scopeAccountId ? 'Todas as contas' : decision?.context.accountName ?? 'Conta selecionada'

  return <section className="ov-card ov-financial-health" aria-labelledby="ov-financial-health-title">
    <header className="ov-card__head"><div><h4 id="ov-financial-health-title">Saúde financeira</h4><p className="ov-meta">{scope} · {data.competence} · Referência {formatDate(data.asOf)}</p></div></header>
    <div className="ov-financial-health__dimensions">
      <article><h5>Liquidez</h5>{!shownAbove && <><p className="ov-meta">Disponibilidade segura à vista</p>
        <FinancialAmount className="ov-mono" value={decision?.safeMargin.ownFundsAmount ?? null} />
        {decision?.safeMargin.ownFundsAmount == null && <p className="ov-meta">{liquidityReason(decision)}</p>}</>}
        <p className="ov-meta">Disponível à vista: fundos próprios após compromissos. Exige saldo conciliado na data de referência.</p>
        <details><summary>Base da disponibilidade</summary><p className="ov-meta">Saldo observado na referência</p><FinancialAmount className="ov-mono" value={owned} />
          <p className="ov-meta">A projeção diária exclui entradas inferidas e respeita a meta de recuperação quando aplicável.</p>
          <SourceLine source={decision?.context.source} updatedAt={decision?.context.lastSyncedAt} queriedAt={null} /></details>
      </article>
      <article><h5>Equilíbrio de caixa</h5>{!shownAbove && <><p>{said?.label ?? 'Dados insuficientes'}</p>
        {said?.withoutInferred && <p className="ov-meta">{said.withoutInferred}</p>}
        <p className="ov-meta">Menor saldo projetado {data.scopeKind === 'all' ? 'entre as contas' : 'da conta'}</p>
        <FinancialAmount className="ov-mono" value={coverage?.minimumBalance ?? null} />
        {coverage?.minimumBalance == null && <p className="ov-meta">{balanceReason(decision)}</p>}
        {verdict?.quality === 'Preliminary' && <p className="ov-meta">Projeção preliminar</p>}</>}
        {coverage?.firstNegativeDate && <p className="ov-meta">Primeiro dia com saldo negativo: {formatDate(coverage.firstNegativeDate)}</p>}
        {coverage?.firstBeyondLimitDate && <p className="ov-meta">Primeiro dia acima do limite: {formatDate(coverage.firstBeyondLimitDate)}</p>}
        <p className="ov-meta">Compromissos considerados na Agenda</p><FinancialAmount className="ov-mono" value={coverage?.obligationsConsidered ?? null} />
        {coverage?.obligationsConsidered && coverage.period !== 'Closed' && <IndicatorItems code="Obligations" label="Compromissos considerados na Agenda" intro={indicatorIntro.Obligations} />}
        <button className="ov-link" type="button" onClick={() => onNavigate('calendar', { month: data.competence, calendarAccount: accountId ?? 'todas' })}>Ver Agenda ›</button>
      </article>
      <article><h5>Endividamento</h5><p className="ov-meta">Cheque especial utilizado no fechamento projetado</p><FinancialAmount className="ov-mono" value={recovery?.expectedClosingUsed ?? null} />
        {recovery?.expectedClosingUsed == null && <p className="ov-meta">{overdraftReason(decision)}</p>}
        {!shownAbove && cost && <><p className="ov-meta">Juros e IOF do cheque especial no mês</p><FinancialAmount className="ov-mono" value={cost.total} /><p className="ov-meta">{overdraftCostDetail(cost) ?? <MissingRateNote cost={cost} />}</p>
          {cost.total !== null && <IndicatorItems code="OverdraftCost" label="Juros e IOF no mês" />}</>}
        {debtPayments && <><p className="ov-meta">Parcelas de dívidas consideradas na Agenda</p><FinancialAmount className="ov-mono" value={debtPayments.total} /></>}
        {recovery?.projectedExitDate && <p>Saída projetada em {formatDate(recovery.projectedExitDate)}</p>}
        <details><summary>Premissas da recuperação</summary><p className="ov-meta">A data considera as entradas registradas e a permanência fora do limite até o fechamento da competência. O indicador cobre o cheque especial da conta selecionada.</p>
          {recovery?.projectedRecovery != null && <><p className="ov-meta">Recuperação projetada no mês</p><FinancialAmount className="ov-mono" value={recovery.projectedRecovery} /></>}
          {recovery?.target != null && <><p className="ov-meta">Meta {recovery.state === 'Fixed' ? 'fixada' : 'provisória'}</p><FinancialAmount className="ov-mono" value={recovery.target} /></>}
        </details>
        {accountId && <button className="ov-link" type="button" onClick={() => onNavigate('planning', { planningTab: 'projection', competence: data.competence, recoveryScope: { kind: 'account', accountId } })}>Ver trajetória ›</button>}
      </article>
      <article><h5>Reserva e proteção</h5>
        {reserve && <><p className="ov-meta">{reserve.name} · Valor alocado no orçamento pessoal</p><FinancialAmount className="ov-mono" value={reserve.allocated} /><p className="ov-meta">{reserve.targetMonths ? `Meta de ${reserve.targetMonths} ${reserve.targetMonths === 1 ? 'mês' : 'meses'} de despesa essencial` : 'Objetivo'}: {money(reserve.target)}</p>
          {reserve.targetBasis === 'Saved' && <p className="ov-meta">A média essencial está indisponível: a meta usa o último valor salvo.</p>}</>}
        <p className="ov-meta">Despesas essenciais cobertas pela reserva</p>
        <p className="financial-amount ov-mono" data-unavailable={essentials?.coverageMonths == null || undefined}>{coverageText(essentials?.coverageMonths ?? null)}</p>
        {essentials?.coverageMonths == null && <p className="ov-meta">{essentialReason(essentials)}</p>}
        {essentials?.monthlyAverage != null && <p className="ov-meta">Média essencial de {money(essentials.monthlyAverage)} por mês, nos últimos três meses fechados, em todas as contas pessoais.</p>}
        {essentials?.monthlyAverage != null && <IndicatorItems code="EssentialSpending" label="Despesas essenciais" intro={indicatorIntro.EssentialSpending} />}
        {essentials?.state === 'Partial' && <p className="ov-meta">Há despesas sem categoria no período: a média pode ser maior e a cobertura, menor.</p>}
        <button className="ov-link" type="button" onClick={() => onNavigate('categories')}>Escolher despesas essenciais ›</button>
        <button className="ov-link" type="button" onClick={() => onNavigate('goals', reserve ? { goalId: reserve.goalId } : undefined)}>Ver objetivos e reservas ›</button>
      </article>
      <IncomeCommitmentCard commitment={data.incomeCommitment} />
      <NetWorthCard workspaceId={workspaceId} opened={opened} onNavigate={onNavigate} />
    </div>
    <FinancialPosition asOf={data.asOf} />
    <button className="ov-link" type="button" onClick={() => onNavigate('planning', { planningTab: 'scenarios', competence: data.competence,
      planningScope: accountId ? { kind: 'account', accountId } : { kind: 'all' } })}>Simular cenários ›</button>
  </section>
}

/** FINUX-66: só o total e o atalho; a composição fica em Objetivos. É lido quando a pessoa abre a Saúde financeira, para não pesar na abertura da página. */
function NetWorthCard({ workspaceId, opened, onNavigate }: { workspaceId: string; opened: boolean; onNavigate: Go }) {
  const { load } = useLoad(workspaceId, useCallback((signal: AbortSignal) => getNetWorthSummary(workspaceId, signal), [workspaceId]), opened)
  const summary = load.state === 'loaded' ? load.data : null
  return <article><h5>Patrimônio líquido</h5><p className="ov-meta">O que você tem menos o que deve, em todas as contas</p>
    {load.state === 'loading' ? <p className="ov-meta" role="status">Carregando…</p> : <FinancialAmount className="ov-mono" value={summary?.net ?? null} />}
    {load.state === 'error' && <p className="ov-meta">Não foi possível carregar o patrimônio agora.</p>}
    {summary?.state === 'Partial' && <p className="ov-meta">Parcial: falta alguma informação para o total ser completo.</p>}
    {summary?.state === 'Unavailable' && <p className="ov-meta">Ainda não há conta com saldo nem bem avaliado.</p>}
    <button className="ov-link" type="button" onClick={() => onNavigate('goals', { goalsTab: 'netWorth' })}>Ver patrimônio ›</button>
  </article>
}

const sourceName = { PjIncome: 'Recebimentos da PJ, antes dos impostos', Repasse: 'Repasse da PJ', Payer: 'Outra receita' }

/** FINUX-40: percentual, partes e base vêm do servidor; sem renda recorrente confiável, o motivo fica no lugar do percentual e o comprometido continua à vista. */
function IncomeCommitmentCard({ commitment }: { commitment: DashboardOverview['incomeCommitment'] }) {
  const percent = commitment?.percent ?? null
  const parts = commitment ? ([['Dívidas', commitment.debts], ['Financiamentos', commitment.financing], ['Parcelas de cartão', commitment.cardInstallments]] as const) : []
  return <article><h5>Comprometimento da renda</h5><p className="ov-meta">Parte da renda recorrente que vai para dívidas, financiamentos e parcelas de cartão no mês</p>
    <p className="financial-amount ov-mono" data-unavailable={percent === null || undefined}>{percent === null ? 'Indisponível' : `${percent.replace('.', ',')}%`}</p>
    {(!commitment || percent === null) && <p className="ov-meta">{commitmentReason(commitment)}</p>}
    {commitment?.committed != null && <><p className="ov-meta">Comprometido no mês</p><FinancialAmount className="ov-mono" value={commitment.committed} />
      <ul className="ov-commitment-parts">{parts.map(([name, value]) => <li key={name}><span>{name}</span><span className="ov-mono">{money(value)}</span></li>)}</ul>
      <IndicatorItems code="IncomeCommitment" label="Comprometido no mês" intro={indicatorIntro.IncomeCommitment} /></>}
    {commitment?.monthlyIncome != null && <details><summary>Base da renda</summary>
      <p className="ov-meta">Renda típica de {money(commitment.monthlyIncome)} por mês: o que se repetiu em cada mês de {shortMonth(commitment.incomeFrom ?? '')} a {shortMonth(commitment.incomeThrough ?? '')}.</p>
      <ul className="ov-commitment-parts">{commitment.sources.map((source, index) => <li key={index}><span>{source.description ?? sourceName[source.kind]}</span><span className="ov-mono">{money(source.monthlyAmount)}</span></li>)}</ul>
    </details>}
    {commitment && percent !== null && commitmentCaveatsOf(commitment).map(caveat => <p key={caveat} className="ov-meta">{caveat}</p>)}
  </article>
}
