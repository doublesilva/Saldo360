import { useCallback, useState, type ReactNode } from 'react'
import { Tag } from '../ui/Tag'
import { getSixMonthPlan, type IntegratedIncome, type IntegratedMonth, type PlanScopeChoice } from '../../api/monthlyPlan'
import { discardPendingDebit } from '../../api/pluggyIntegration'
import { formatDate } from '../../money'
import { OperationalError } from '../OperationalFeedback'
import { CoverageLine } from './OverviewProvenance'
import { isNegative, isZeroAmount, money, monthTitle, periodLabels } from './overviewText'
import type { SixMonthLoad } from './useSixMonthPlan'
import { useLoad } from './useLoad'
import type { Go } from './Overview'

export function OverviewMonthlyCash({ competence, plan, workspaceId, scope, refreshKey, onNavigate, onDiscarded }: { competence: string; plan: SixMonthLoad; workspaceId: string; scope: PlanScopeChoice; refreshKey: number; onNavigate: Go; onDiscarded: () => void }) {
  const { load, retry } = plan
  const projection = load.state === 'loaded' ? load.data.integrated : null
  const month = projection?.months.find(item => item.competence === competence)
  const cash = month?.monthlyCash
  const limit = month?.overdraft
  const past = month?.periodKind === 'Past'
  const taxConfigured = projection?.incomeForecastActive && !projection.incomeInferred
  const [discarding, setDiscarding] = useState<string | null>(null)
  const [discardError, setDiscardError] = useState(false)
  async function discard(id: string) {
    if (discarding || !window.confirm('Descartar este agendamento bancário das projeções?')) return
    setDiscarding(id)
    setDiscardError(false)
    try {
      await discardPendingDebit(workspaceId, id)
      onDiscarded()
    } catch {
      setDiscardError(true)
    } finally {
      setDiscarding(null)
    }
  }

  return <section className="ov-card ov-summary" aria-labelledby="ov-monthly-cash-title" aria-busy={load.state === 'loading' || undefined}>
    <header className="ov-card__head">
      <div>
        <h3 id="ov-monthly-cash-title">Fluxo de caixa PF e PJ</h3>
        <p className="ov-meta">{monthTitle(competence)}{projection && ` · PF: ${projection.pfAccountName ?? 'Conta PF'} · PJ: ${projection.pjAccountName ?? 'Conta PJ'}`}</p>
      </div>
      {month && <Tag>{past ? periodLabels.Past : 'Projeção do mês'}</Tag>}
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
          <Metric label="Despesas PF" value={cash.pfExpenses} detail="Inclui faturas e demais compromissos atribuídos à conta PF.">
            {cash.expenseDetails && <details className="ov-details">
              <summary>Composição das despesas PF</summary>
              <dl className="ov-flow">
                <div><dt>Realizadas</dt><dd>{money(cash.expenseDetails.realized)}</dd></div>
                <div><dt>Recorrências e outras pendências</dt><dd>{money(cash.expenseDetails.ordinaryPending)}</dd></div>
                <div><dt>Parcelas de dívidas</dt><dd>{money(cash.expenseDetails.debtPending)}</dd></div>
                <div><dt>Faturas a pagar</dt><dd>{money(cash.expenseDetails.cardPending)}</dd></div>
                <div><dt>Débitos bancários sem compromisso correspondente</dt><dd>{money(cash.expenseDetails.bankPendingUncovered)}</dd></div>
                <div><dt>Outras saídas</dt><dd>{money(cash.expenseDetails.otherPending)}</dd></div>
              </dl>
              {projection?.pfAccountId && <button type="button" className="ov-link" onClick={() => onNavigate('calendar', { month: competence, calendarAccount: projection.pfAccountId ?? undefined })}>Ver lançamentos na Agenda ›</button>}
            </details>}
          </Metric>
          <Metric label="Despesas PJ" value={cash.pjExpenses} detail="Inclui compromissos atribuídos à conta PJ." />
          <Metric label="Reserva tributária PJ" value={taxConfigured || month.pj.taxObligationRegistered ? month.pj.taxReserve : null}
            detail={!taxConfigured && !month.pj.taxObligationRegistered ? 'Previsão tributária indisponível neste recorte.'
              : `${month.pj.taxReserveProjected ? 'Inclui recebimentos projetados do mês anterior.' : 'Baseada nos recebimentos efetivos do mês anterior.'}${
                month.pj.taxObligationRegistered && month.pj.taxPaid ? ` Tributos pagos ou cadastrados: ${money(month.pj.taxPaid)}; restante previsto: ${money(month.pj.taxRemaining ?? '0.00')}.` : ''}`} />
          <Metric label="Recuperação do cheque especial PF" value={limit?.recovery}
            detail={limit ? `Limite usado: ${money(limit.usedStart)} → ${money(limit.usedEnd)}${limit.available === null ? '' : ` · Disponível ao fim: ${money(limit.available)}`}` : undefined} />
          <Metric label="Resultado de caixa PF do mês" value={cash.pfResult}
            detail={`Saldo bancário ${past ? 'realizado' : 'projetado'} no fechamento: ${month.pf.closing === null ? 'indisponível' : money(month.pf.closing)}.`}>
            <details className="ov-details">
              <summary>Composição do resultado de caixa PF</summary>
              <dl className="ov-flow">
                <div><dt>Entradas, incluindo repasses</dt><dd>{money(cash.pfEntries)}</dd></div>
                <div><dt>Despesas</dt><dd>{money(cash.pfExpenses)}</dd></div>
                <div><dt>Transferências enviadas</dt><dd>{money(cash.pfTransfersOut)}</dd></div>
              </dl>
            </details>
          </Metric>
        </div>
        {cash.expenseDetails && <CommitmentComparison competence={competence} workspaceId={workspaceId} scope={scope} refreshKey={refreshKey} onNavigate={onNavigate} />}
        {Boolean(cash.expenseDetails?.bankDebits?.length) && <details className="ov-details">
          <summary>Conferir débitos bancários pendentes</summary>
          {discardError && <p role="alert">Falha ao descartar o agendamento. Atualize a página e tente novamente.</p>}
          <ul className="ov-figure__caption">{cash.expenseDetails?.bankDebits?.map(debit => <li key={debit.id}>
            {formatDate(debit.date)} · {debit.description} · {money(debit.amount)} · {debit.state === 'Covered' ? 'Já coberto por compromisso' : debit.state === 'Ambiguous' ? `Em análise, fora do total (${debit.candidateCount} vínculo(s) possível(is))` : 'Incluído uma vez no caixa'}
            {' '}<button type="button" className="ov-link" disabled={discarding !== null} onClick={() => void discard(debit.id)}>Descartar agendamento</button>
          </li>)}</ul>
        </details>}
        <CoverageLine partial={!month.complete} reasons={month.quality} />
      </>}
  </section>
}

function CommitmentComparison({ competence, workspaceId, scope, refreshKey, onNavigate }: { competence: string; workspaceId: string; scope: PlanScopeChoice; refreshKey: number; onNavigate: Go }) {
  const [open, setOpen] = useState(false)
  const { load, retry } = useLoad(`${workspaceId}|${competence}|${scope.kind}:${scope.accountId ?? ''}|${refreshKey}`,
    useCallback((signal: AbortSignal) => getSixMonthPlan(workspaceId, competence, scope, signal), [workspaceId, competence, scope]), open)
  const view = load.state === 'loaded' ? load.data.integrated : null
  const months = view?.months ?? []
  const pfAccountId = view?.pfAccountId
  return <details className="ov-details" onToggle={event => setOpen(event.currentTarget.open)}>
    <summary>Comparar compromissos PF por mês</summary>
    {open && <>
      <p className="ov-meta">Compare as obrigações antes de interpretar uma queda projetada como economia. A coluna em análise fica fora das saídas até haver evidência de que o débito é distinto.</p>
      {load.state === 'loading' ? <p role="status">Carregando os próximos meses…</p>
        : load.state === 'error' ? <OperationalError error={load.error} onRetry={retry} />
          : months.length === 0 ? <p>Comparação indisponível para este recorte.</p>
            : <div className="ov-table-wrap" tabIndex={0} role="region" aria-label="Compromissos PF por mês"><table className="ov-table">
              <thead><tr><th>Mês</th><th>Despesas realizadas</th><th>Recorrências e outras pendências</th><th>Parcelas de dívidas</th><th>Faturas a pagar</th><th>Débitos sem obrigação correspondente</th><th>Outras saídas</th><th>Em análise</th><th>Cobertura</th></tr></thead>
              <tbody>{months.map(item => {
                const detail = item.monthlyCash?.expenseDetails
                return <tr key={item.competence}><th scope="row">{pfAccountId ? <button type="button" className="ov-link" onClick={() => onNavigate('calendar', { month: item.competence, calendarAccount: pfAccountId })}>{item.competence}</button> : item.competence}</th>{detail ? <>
                  <td>{money(detail.realized)}</td><td>{money(detail.ordinaryPending)}</td><td>{money(detail.debtPending)}</td><td>{money(detail.cardPending)}</td>
                  <td>{money(detail.bankPendingUncovered)}</td><td>{money(detail.otherPending)}</td><td>{money(detail.bankPendingAmbiguous)}</td><td>{item.complete ? 'Completa' : 'Parcial'}</td>
                </> : <td colSpan={8}>Indisponível</td>}</tr>
              })}</tbody>
            </table></div>}
    </>}
  </details>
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
      {transfer.receipt != null &&
        <p>Recebimento PJ {money(transfer.receipt)} − imposto sobre o recebimento do mês anterior {money(transfer.taxReserve)} − despesas PJ do mês {money(transfer.monthExpenses ?? '0.00')}.</p>}
      {(transfer.receipt == null || transfer.limitedByBalance) && transfer.minimumBalance !== null && transfer.minimumBalanceDate && transfer.windowEnd &&
        <p>{transfer.limitedByBalance ? 'Limitado ao que a PJ pode ceder sem ficar abaixo das reservas. ' : ''}Janela até {formatDate(transfer.windowEnd)}. Dia que limita o repasse: {formatDate(transfer.minimumBalanceDate)}. Saldo PJ nesse dia: {money(transfer.minimumBalance)}.
          Reserva tributária aplicável: {money(transfer.taxReserve)}. Reserva operacional: {money(transfer.operationalReserve)}.</p>}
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
