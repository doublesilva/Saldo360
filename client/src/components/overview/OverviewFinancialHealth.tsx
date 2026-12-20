import type { DashboardOverview } from '../../api/overview'
import { formatDate } from '../../money'
import type { Go } from './Overview'
import { FinancialAmount } from '../FinancialAmount'
import { SourceLine } from './OverviewProvenance'
import { money } from './overviewText'
import { missingRateText, overdraftCostDetail, verdictText } from './decisionText'
import { FinancialPosition } from '../FinancialPosition'

export function OverviewFinancialHealth({ data, onNavigate }: { data: DashboardOverview; onNavigate: Go }) {
  const decision = data.decision
  const budget = data.pfBudgetControl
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
      <article><h5>Liquidez</h5><p className="ov-meta">Disponibilidade segura à vista</p>
        <FinancialAmount className="ov-mono" value={decision?.safeMargin.ownFundsAmount ?? null} />
        <p className="ov-meta">Fundos próprios após compromissos. Exige saldo conciliado na data de referência.</p>
        <details><summary>Base da disponibilidade</summary><p className="ov-meta">Saldo observado na referência</p><FinancialAmount className="ov-mono" value={owned} />
          <p className="ov-meta">A projeção diária exclui entradas inferidas e respeita a meta de recuperação quando aplicável.</p>
          <SourceLine source={decision?.context.source} updatedAt={decision?.context.lastSyncedAt} queriedAt={null} /></details>
      </article>
      <article><h5>Equilíbrio de caixa</h5><p>{said?.label ?? 'Dados insuficientes'}</p>
        {said?.withoutInferred && <p className="ov-meta">{said.withoutInferred}</p>}
        <p className="ov-meta">Menor saldo projetado {data.scopeKind === 'all' ? 'entre as contas' : 'da conta'}</p>
        <FinancialAmount className="ov-mono" value={coverage?.minimumBalance ?? null} />
        {verdict?.quality === 'Preliminary' && <p className="ov-meta">Projeção preliminar</p>}
        {coverage?.firstNegativeDate && <p className="ov-meta">Primeiro dia com saldo negativo: {formatDate(coverage.firstNegativeDate)}</p>}
        {coverage?.firstBeyondLimitDate && <p className="ov-meta">Primeiro dia acima do limite: {formatDate(coverage.firstBeyondLimitDate)}</p>}
        <p className="ov-meta">Compromissos considerados na Agenda</p><FinancialAmount className="ov-mono" value={coverage?.obligationsConsidered ?? null} />
        <button className="ov-link" type="button" onClick={() => onNavigate('calendar', { month: data.competence, calendarAccount: accountId ?? 'todas' })}>Ver Agenda ›</button>
      </article>
      <article><h5>Controle orçamentário</h5><p className="ov-meta">Consumo projetado · Todas as contas PF</p><FinancialAmount className="ov-mono" value={budget?.total?.projected ?? null} />
        {budget?.state === 'Partial' && <p className="ov-meta">Dado parcial: o motivo está em Orçamento mensal</p>}
        <button className="ov-link" type="button" onClick={() => onNavigate('budgets', { competence: data.competence })}>Ver orçamento ›</button>
      </article>
      <article><h5>Endividamento</h5><p className="ov-meta">Cheque especial utilizado no fechamento projetado</p><FinancialAmount className="ov-mono" value={recovery?.expectedClosingUsed ?? null} />
        {cost && <><p className="ov-meta">Juros e IOF do cheque especial no mês</p><FinancialAmount className="ov-mono" value={cost.total} /><p className="ov-meta">{overdraftCostDetail(cost) ?? missingRateText(cost)}</p></>}
        {debtPayments && <><p className="ov-meta">Parcelas de dívidas consideradas na Agenda</p><FinancialAmount className="ov-mono" value={debtPayments.total} /></>}
        {recovery?.projectedExitDate && <p>Saída projetada em {formatDate(recovery.projectedExitDate)}</p>}
        <details><summary>Premissas da recuperação</summary><p className="ov-meta">A data considera as entradas registradas e a permanência fora do limite até o fechamento da competência. O indicador cobre o cheque especial da conta selecionada.</p>
          {recovery?.projectedRecovery != null && <><p className="ov-meta">Recuperação projetada no mês</p><FinancialAmount className="ov-mono" value={recovery.projectedRecovery} /></>}
          {recovery?.target != null && <><p className="ov-meta">Meta {recovery.state === 'Fixed' ? 'fixada' : 'provisória'}</p><FinancialAmount className="ov-mono" value={recovery.target} /></>}
        </details>
        {accountId && <button className="ov-link" type="button" onClick={() => onNavigate('planning', { planningTab: 'six', competence: data.competence, recoveryScope: { kind: 'account', accountId } })}>Ver trajetória ›</button>}
      </article>
      <article><h5>Reserva e proteção</h5>
        {reserve && <><p className="ov-meta">{reserve.name} · Valor alocado no orçamento pessoal</p><FinancialAmount className="ov-mono" value={reserve.allocated} /><p className="ov-meta">Objetivo: {money(reserve.target)}</p></>}
        <p className="ov-meta">Cobertura de despesas essenciais indisponível.</p>
        <button className="ov-link" type="button" onClick={() => onNavigate('goals', reserve ? { goalId: reserve.goalId } : undefined)}>Ver objetivos e reservas ›</button>
      </article>
    </div>
    <FinancialPosition allocated={reserve?.allocated} asOf={data.asOf} />
    <button className="ov-link" type="button" onClick={() => onNavigate('planning', { planningTab: 'scenarios', competence: data.competence,
      planningScope: accountId ? { kind: 'account', accountId } : { kind: 'all' } })}>Simular cenários ›</button>
  </section>
}
