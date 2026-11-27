import type { ReactNode } from 'react'
import type { IntegratedIncome, IntegratedMonth } from '../../api/monthlyPlan'
import { formatDate } from '../../money'
import { OperationalError } from '../OperationalFeedback'
import { CoverageLine } from './OverviewProvenance'
import { isNegative, isZeroAmount, money, monthTitle, periodLabels } from './overviewText'
import type { SixMonthLoad } from './useSixMonthPlan'

export function OverviewMonthlyCash({ competence, plan }: { competence: string; plan: SixMonthLoad }) {
  const { load, retry } = plan
  const projection = load.state === 'loaded' ? load.data.integrated : null
  const month = projection?.months.find(item => item.competence === competence)
  const cash = month?.monthlyCash
  const limit = month?.overdraft
  const past = month?.periodKind === 'Past'

  return <section className="ov-card ov-summary" aria-labelledby="ov-monthly-cash-title" aria-busy={load.state === 'loading' || undefined}>
    <header className="ov-card__head">
      <div>
        <h3 id="ov-monthly-cash-title">Fluxo de caixa PF e PJ</h3>
        <p className="ov-meta">{monthTitle(competence)}{projection && ` · PF: ${projection.pfAccountName ?? 'Conta PF'} · PJ: ${projection.pjAccountName ?? 'Conta PJ'}`}</p>
      </div>
      {month && <span className="ov-tag">{past ? periodLabels.Past : 'Projeção do mês'}</span>}
    </header>
    {load.state === 'loading' ? <p className="ov-meta">Carregando fluxo de caixa.</p>
      : load.state === 'error' ? <OperationalError error={load.error} onRetry={retry} />
      : !month || !cash ? <p className="ov-meta">Fluxo integrado PF e PJ indisponível para esta competência.</p>
      : <>
        <div className="ov-summary__flows">
          <Metric label={past ? 'Recebimentos PJ' : 'Recebimentos PJ previstos'} value={cash.pjIncome}
            detail={!past ? `A receber: ${money(month.pj.pendingIncome)}${month.income.paymentDate ? ` · Previsão em ${formatDate(month.income.paymentDate)}` : ''}${month.income.inferred ? ' · Receita estimada' : ''}` : undefined}>
            <IncomeBasis income={month.income} />
          </Metric>
          <Metric label="Entradas PF para pagar despesas" value={cash.pfEntries}
            detail={`Receitas próprias PF: ${money(cash.pfIncome)}`}>
            <TransferBreakdown total={cash.pfTransfersIn} transfers={month.transfers} />
          </Metric>
          <Metric label="Despesas PF" value={cash.pfExpenses} detail="Inclui faturas e demais compromissos atribuídos à conta PF." />
          <Metric label="Despesas PJ" value={cash.pjExpenses} detail="Inclui compromissos atribuídos à conta PJ." />
          <Metric label="Recuperação do cheque especial PF" value={limit?.recovery}
            detail={limit ? `Limite usado: ${money(limit.usedStart)} → ${money(limit.usedEnd)}${limit.available === null ? '' : ` · Disponível ao fim: ${money(limit.available)}`}` : undefined} />
          <Metric label="Resultado de caixa PF do mês" value={cash.pfResult}
            detail={`Após despesas e ${money(cash.pfTransfersOut)} em transferências enviadas. Saldo ao fim: ${month.pf.closing === null ? 'indisponível' : money(month.pf.closing)}.`} />
        </div>
        <CoverageLine partial={!month.complete} reasons={month.quality} />
      </>}
  </section>
}

function TransferBreakdown({ total, transfers }: { total: string; transfers: IntegratedMonth['transfers'] }) {
  return <details className="ov-details">
    <summary>Transferências recebidas PF · {money(total)}</summary>
    <ul className="ov-figure__caption">
      <li>Repasses PJ → PF realizados: {money(transfers.realizedPjToPf)}</li>
      <li>Repasses PJ → PF cadastrados a receber: {money(transfers.plannedPjToPf)}</li>
      <li>Repasses PJ → PF projetados automaticamente: {money(transfers.autoProjectedPjToPf ?? '0.00')}</li>
      {transfers.otherPfTransfersIn != null && !isZeroAmount(transfers.otherPfTransfersIn) &&
        <li>Demais transferências ou diferenças de conciliação: {money(transfers.otherPfTransfersIn)}</li>}
    </ul>
    {transfers.registeredTransfers?.map(transfer => <p key={`${transfer.realized}-${transfer.id}`} className="ov-figure__caption">
      {formatDate(transfer.date)} · {transfer.realized ? "Repasse realizado" : "Repasse cadastrado"} de {money(transfer.amount)}
    </p>)}
    {transfers.automaticTransfers?.map(transfer => <div key={transfer.date} className="ov-figure__caption">
      <p>{formatDate(transfer.date)} · Repasse automático de {money(transfer.amount)}</p>
      {transfer.minimumBalance !== null && transfer.minimumBalanceDate && transfer.windowEnd &&
        <p>Janela até {formatDate(transfer.windowEnd)}. Menor saldo PJ: {money(transfer.minimumBalance)} em {formatDate(transfer.minimumBalanceDate)}.
          Reserva tributária sobre o recebido no mês anterior: {money(transfer.taxReserve)}. Reserva operacional: {money(transfer.operationalReserve)}.</p>}
    </div>)}
  </details>
}

function IncomeBasis({ income }: { income: IntegratedIncome }) {
  if (income.inferred) return <p className="ov-figure__caption">Estimativa pelo histórico de recebimentos PJ.</p>
  if (!income.workedCompetence || income.expectedGross === null) return null

  const calculation = income.billableDays !== null && income.hoursPerDay !== null && income.hourlyRate !== null
    ? `${income.billableDays} dias faturáveis × ${income.hoursPerDay.replace('.', ',')} h/dia × ${money(income.hourlyRate)}/h`
    : null
  return <p className="ov-figure__caption">
    {monthTitle(income.workedCompetence)} trabalhado · Valor bruto previsto {money(income.expectedGross)}
    {income.adjusted ? ' · Previsão com ajuste' : calculation && ` · ${calculation}`}
  </p>
}

function Metric({ label, value, detail, children }: { label: string; value: string | null | undefined; detail?: string; children?: ReactNode }) {
  return <article className="ov-figure ov-figure--boxed" aria-label={label}>
    <h4 className="ov-label">{label}</h4>
    <p className={`ov-figure__value${isNegative(value ?? null) ? ' ov-negative' : ''}`}>{value == null ? 'Indisponível' : money(value)}</p>
    {detail && <p className="ov-figure__caption">{detail}</p>}
    {children}
  </article>
}
