import { useEffect, useRef, useState, type FormEvent } from 'react'
import { toUserMessage } from '../api/apiErrors'
import type { DebtStatus, FinancialDebt } from '../api/debts'
import { trackRecurrence, updateTrackedDebt, type TrackedContract, type TrackingSuggestion } from '../api/debtTracking'
import { decimalToInput, formatBrlDecimal, formatDate, parseAmount } from '../money'
import { FormTitle } from './ui/FormTitle'

const debtTypes: readonly [string, string][] = [
  ['VehicleFinancing', 'Financiamento de veículo'], ['Mortgage', 'Financiamento imobiliário'], ['PersonalLoan', 'Empréstimo pessoal'],
  ['BusinessLoan', 'Empréstimo empresarial'], ['RenegotiatedDebt', 'Dívida renegociada'], ['Other', 'Outro'],
]
const installments = (count: number) => `${count} ${count === 1 ? 'parcela' : 'parcelas'}`

/** Recorrências que parecem financiamento e ainda não têm contrato. É sugestão: a categoria pode reunir também outras despesas. */
export function TrackingSuggestions({ items, onTrack }: { items: TrackingSuggestion[]; onTrack: (item: TrackingSuggestion) => void }) {
  if (items.length === 0) return null
  return <details className="debt-suggestions">
    <summary>{items.length === 1 ? '1 recorrência parece ser um financiamento' : `${items.length} recorrências parecem ser financiamentos`}</summary>
    <p className="meta">Cadastre o contrato para ver quantas parcelas faltam. A recorrência continua igual e nada é contado duas vezes.</p>
    <ul>{items.map(item => <li key={item.recurrenceId}>
      <span><strong>{item.description}</strong><small>{formatBrlDecimal(item.amount)} por mês · {item.accountName} · {item.categoryPath}</small></span>
      <button type="button" aria-label={`Acompanhar ${item.description} como dívida`} onClick={() => onTrack(item)}>Acompanhar como dívida</button>
    </li>)}</ul>
  </details>
}

/** Cadastro ou edição do contrato de uma recorrência. Conta e valor da parcela não são perguntados: são os da recorrência. */
export function TrackedDebtForm({ workspaceId, source, onDone, onCancel }: {
  workspaceId: string; source: TrackingSuggestion | FinancialDebt; onDone: (debt: FinancialDebt) => void; onCancel: () => void
}) {
  const debt = 'id' in source ? source : null
  const suggestion = 'id' in source ? null : source
  const count = debt ? debt.installmentCount : suggestion!.occurrenceCount
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const form = useRef<HTMLFormElement>(null)
  const inFlight = useRef(false)
  // O formulário abre longe do botão que o pediu: leva a pessoa até ele.
  useEffect(() => { form.current?.querySelector('input')?.focus() }, [])

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (inFlight.current) return
    const data = new FormData(event.currentTarget)
    const text = (name: string) => String(data.get(name) ?? '').trim()
    const principal = parseAmount(text('principal'), 'O valor do contrato')
    const balance = parseAmount(text('balance'), 'O saldo devedor')
    const rate = parseAmount(text('rate'), 'A taxa')
    const invalid = [principal, balance, rate].find(value => value.kind === 'invalid')
    if (invalid?.kind === 'invalid') return setError(invalid.message)
    if (principal.kind !== 'ok') return setError('Informe o valor do contrato.')
    if (balance.kind === 'ok' && !text('balanceDate')) return setError('Informe a data do saldo devedor.')
    const contract: TrackedContract = {
      name: text('name'), description: debt?.description ?? null, debtType: text('type'), lenderName: text('lender') || null, originalPrincipal: principal.text,
      outstandingBalance: balance.kind === 'ok' ? balance.text : null, balanceReferenceDate: balance.kind === 'ok' ? text('balanceDate') : null, contractDate: text('contractDate'),
      installmentCount: Number.parseInt(text('count'), 10), paidInstallmentCount: Number.parseInt(text('paid'), 10),
      interestRate: rate.kind === 'ok' ? rate.text : null, interestRatePeriod: rate.kind === 'ok' ? text('ratePeriod') : null,
    }
    if (contract.paidInstallmentCount > contract.installmentCount) return setError('As parcelas pagas não podem passar do total.')
    inFlight.current = true; setBusy(true); setError(null)
    try { onDone(debt ? await updateTrackedDebt(workspaceId, debt, contract) : await trackRecurrence(workspaceId, suggestion!.recurrenceId, contract)) }
    catch (failure) { setError(toUserMessage(failure)) }
    finally { inFlight.current = false; setBusy(false) }
  }

  const account = suggestion ? ` · ${suggestion.accountName}` : ''
  const amount = debt ? debt.installmentAmount : suggestion!.amount
  return <form ref={form} className="form debt-tracking-form" onSubmit={submit} aria-labelledby="tracked-debt-title">
    <FormTitle id="tracked-debt-title">{debt ? 'Editar contrato' : 'Acompanhar como dívida'}</FormTitle>
    <p className="meta">Recorrência: {debt ? debt.tracking?.recurrenceDescription : suggestion!.description}{amount && ` · ${formatBrlDecimal(amount)} por mês`}{account}</p>
    <label>Nome<input name="name" defaultValue={debt?.name ?? suggestion!.description} maxLength={160} required /></label>
    <label>Tipo<select name="type" defaultValue={debt?.debtType ?? ''} required>{!debt && <option value="" disabled>Selecione</option>}{debtTypes.map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select></label>
    <label>Credor (opcional)<input name="lender" defaultValue={debt?.lenderName ?? ''} maxLength={160} /></label>
    <label>Valor do contrato<input name="principal" inputMode="decimal" defaultValue={debt ? decimalToInput(debt.originalPrincipal) : ''} required /></label>
    <label>Data do contrato<input name="contractDate" type="date" defaultValue={debt?.contractDate ?? ''} required /></label>
    <label>Total de parcelas<input name="count" type="number" min="1" step="1" defaultValue={count ?? ''} required /></label>
    <label>Parcelas pagas até hoje<input name="paid" type="number" min="0" step="1" defaultValue={debt?.paidInstallmentCount ?? ''} aria-describedby="tracked-debt-paid" required /></label>
    <p className="meta" id="tracked-debt-paid">Daqui em diante, cada baixa do banco soma uma.</p>
    <label>Saldo devedor (opcional)<input name="balance" inputMode="decimal" defaultValue={debt?.outstandingBalance ? decimalToInput(debt.outstandingBalance) : ''} /></label>
    <label>Data do saldo<input name="balanceDate" type="date" defaultValue={debt?.balanceReferenceDate ?? ''} /></label>
    <label>Taxa de juros em % (opcional)<input name="rate" inputMode="decimal" defaultValue={debt?.interestRate ? decimalToInput(debt.interestRate) : ''} /></label>
    <label>Período da taxa<select name="ratePeriod" defaultValue={debt?.interestRatePeriod ?? 'Monthly'}><option value="Monthly">Ao mês</option><option value="Annual">Ao ano</option></select></label>
    {error && <p className="field-error" role="alert">{error}</p>}
    <div className="form__actions"><button type="submit" className="button--primary" disabled={busy}>{busy ? 'Salvando…' : 'Salvar'}</button><button type="button" onClick={onCancel} disabled={busy}>Cancelar</button></div>
  </form>
}

/** Detalhe do contrato: as parcelas são as da recorrência, então aqui não há parcela para criar nem pagamento para registrar. */
export function TrackedDebtDetails({ debt, statusLabel, busy, onEdit, onSettle, onStop }: {
  debt: FinancialDebt; statusLabel: Record<DebtStatus, string>; busy: boolean; onEdit: () => void; onSettle: () => void; onStop: () => void
}) {
  const [confirming, setConfirming] = useState(false)
  const tracking = debt.tracking!
  const total = debt.installmentCount ?? 0
  const paid = debt.paidInstallmentCount ?? 0
  return <article className="card debt-tracked" aria-labelledby="debt-detail-title">
    <h2 id="debt-detail-title">{debt.name}</h2>
    <p><strong>{paid} de {installments(total)} {paid === 1 ? 'paga' : 'pagas'}</strong> · {tracking.remainingInstallments === 0 ? 'nenhuma restante' : `${tracking.remainingInstallments === 1 ? 'falta' : 'faltam'} ${tracking.remainingInstallments}`}</p>
    <progress max={total} value={paid} aria-label="Parcelas pagas" />
    <p className="meta">{tracking.paidSince === 0 ? `Informado em ${formatDate(tracking.countDate)}. Cada baixa do banco soma uma parcela.` : `Inclui ${installments(tracking.paidSince)} com baixa depois de ${formatDate(tracking.countDate)}.`}</p>
    {tracking.recurrenceStatus !== 'Active' && debt.status !== 'Settled' && <p className="notice">A recorrência “{tracking.recurrenceDescription}” não está mais ativa. Os próximos meses não entram na Agenda e novas parcelas podem não ser contadas.</p>}
    {tracking.remainingInstallments === 0 && tracking.recurrenceStatus === 'Active' && <p className="notice">Todas as parcelas foram pagas, mas a recorrência “{tracking.recurrenceDescription}” segue ativa. Encerre-a em Recorrências se não houver mais cobrança.</p>}
    <dl>
      <div><dt>Situação</dt><dd>{statusLabel[debt.status]}</dd></div>
      <div><dt>Parcela</dt><dd>{debt.installmentAmount === null ? '—' : formatBrlDecimal(debt.installmentAmount)}</dd></div>
      <div><dt>Recorrência</dt><dd>{tracking.recurrenceDescription}</dd></div>
      <div><dt>Credor</dt><dd>{debt.lenderName ?? 'Não informado'}</dd></div>
      <div><dt>Valor do contrato</dt><dd>{formatBrlDecimal(debt.originalPrincipal)} em {formatDate(debt.contractDate)}</dd></div>
      <div><dt>Saldo devedor</dt><dd>{debt.outstandingBalance === null ? 'Não informado' : `${formatBrlDecimal(debt.outstandingBalance)}${debt.balanceReferenceDate ? `, informado para ${formatDate(debt.balanceReferenceDate)}` : ''}`}</dd></div>
      {debt.interestRate !== null && <div><dt>Juros</dt><dd>{decimalToInput(debt.interestRate)}% {debt.interestRatePeriod === 'Annual' ? 'ao ano' : 'ao mês'}</dd></div>}
    </dl>
    {confirming
      ? <div role="group" aria-label="Confirmar" className="debt-tracked__confirm"><p>Deixar de acompanhar? O contrato sai da lista. A recorrência e os lançamentos não mudam.</p>
        <div className="form__actions"><button type="button" disabled={busy} onClick={onStop}>Deixar de acompanhar</button><button type="button" disabled={busy} onClick={() => setConfirming(false)}>Voltar</button></div></div>
      : <div className="form__actions"><button type="button" disabled={busy} onClick={onEdit}>Editar contrato</button>
        {debt.status !== 'Settled' && <button type="button" disabled={busy} onClick={onSettle}>Marcar como quitada</button>}
        <button type="button" disabled={busy} onClick={() => setConfirming(true)}>Deixar de acompanhar</button></div>}
  </article>
}
