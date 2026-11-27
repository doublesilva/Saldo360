import { formatDate } from '../../money'
import { OperationalError } from '../OperationalFeedback'
import { CoverageLine } from './OverviewProvenance'
import { isNegative, money, monthTitle, periodLabels } from './overviewText'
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
            detail={!past ? `A receber: ${money(month.pj.pendingIncome)}${month.income.paymentDate ? ` · Previsão em ${formatDate(month.income.paymentDate)}` : ''}${month.income.inferred ? ' · Receita estimada' : ''}` : undefined} />
          <Metric label="Entradas PF para pagar despesas" value={cash.pfEntries}
            detail={`Receitas ${money(cash.pfIncome)} + transferências recebidas ${money(cash.pfTransfersIn)}`} />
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

function Metric({ label, value, detail }: { label: string; value: string | null | undefined; detail?: string }) {
  return <article className="ov-figure ov-figure--boxed" aria-label={label}>
    <h4 className="ov-label">{label}</h4>
    <p className={`ov-figure__value${isNegative(value ?? null) ? ' ov-negative' : ''}`}>{value == null ? 'Indisponível' : money(value)}</p>
    {detail && <p className="ov-figure__caption">{detail}</p>}
  </article>
}
