import { useState, type FormEvent } from 'react'
import { simulateFinancialPlan, type FinancialSimulation, type PlanScopeChoice, type SimulationKind } from '../api/monthlyPlan'
import { formatBrlDecimal, formatDate, isZeroDecimal, parseAmount } from '../money'

const kinds: Record<SimulationKind, { title: string; amount: string; months: string; assumption: string }> = {
  purchase: { title: 'Compra e parcelamento', amount: 'Total da compra com juros, se houver', months: 'Número de parcelas', assumption: 'Informe o primeiro mês de pagamento. A simulação distribui o total em parcelas mensais, com ajuste de centavos nas primeiras parcelas. Para o orçamento, pressupõe reconhecimento na competência de cada parcela.' },
  saving: { title: 'Redução de despesas', amount: 'Redução mensal', months: 'Meses de redução', assumption: 'Considere somente despesas que você pode reduzir e que já estão nas obrigações projetadas da conta. A hipótese começa na competência informada.' },
  debt: { title: 'Renegociação de dívida', amount: 'Nova parcela com juros e encargos recorrentes', months: 'Número de novas parcelas', assumption: 'A proposta substitui, a partir da mesma competência, parcelas atuais já incluídas no caixa projetado. Informe a nova parcela integral e, separadamente, entrada e encargos à vista.' },
}

const money = (value: string | null) => value === null ? 'Indisponível' : formatBrlDecimal(value)

export function FinancialSimulator({ workspaceId, competence, scope }: { workspaceId: string; competence: string; scope: PlanScopeChoice }) {
  const [kind, setKind] = useState<SimulationKind>('purchase')
  const [result, setResult] = useState<FinancialSimulation | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const fields = kinds[kind]

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const form = new FormData(event.currentTarget)
    const amount = (key: string, zeroAllowed = false) => {
      const parsed = parseAmount(String(form.get(key) ?? ''))
      if (parsed.kind !== 'ok' || parsed.text.startsWith('-') || (!zeroAllowed && isZeroDecimal(parsed.text))) throw new Error('Informe valores monetários válidos.')
      return parsed.text
    }
    setResult(null)
    setError(null)
    setBusy(true)
    try {
      const input = { kind, amount: amount('amount'), months: Number(form.get('months')),
        ...(kind === 'debt' ? { currentInstallment: amount('current'), currentMonths: Number(form.get('currentMonths')), upfront: amount('upfront', true) } : {}) }
      setResult(await simulateFinancialPlan(workspaceId, competence, scope, input))
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Falha na simulação.')
    } finally { setBusy(false) }
  }

  return <details className="planning-simulator">
    <summary>Simular compra, redução de despesa ou renegociação</summary>
    <form onSubmit={submit} onChange={() => { setResult(null); setError(null) }} aria-busy={busy}>
      <fieldset disabled={busy}>
        <legend>Premissas da simulação</legend>
        <p className="meta">Compare com a projeção base. Os resultados são temporários e as operações simuladas ficam fora dos lançamentos e das metas vigentes.</p>
        <label>Tipo de simulação<select value={kind} onChange={event => setKind(event.target.value as SimulationKind)}>
          {Object.entries(kinds).map(([id, option]) => <option key={id} value={id}>{option.title}</option>)}
        </select></label>
        <p className="meta">Primeira competência: {competence}. {fields.assumption}</p>
        <div className="form-row" key={kind}>
          <label>{fields.amount}<input name="amount" inputMode="decimal" required /></label>
          <label>{fields.months}<input name="months" type="number" min="1" max="36" defaultValue="1" required /></label>
          {kind === 'debt' && <>
            <label>Parcela atual<input name="current" inputMode="decimal" required /></label>
            <label>Parcelas atuais restantes<input name="currentMonths" type="number" min="1" max="36" required /></label>
            <label>Entrada e encargos à vista<input name="upfront" inputMode="decimal" defaultValue="0,00" required /></label>
          </>}
        </div>
        <button type="submit" className="button--primary">{busy ? 'Simulando…' : 'Comparar com a base'}</button>
      </fieldset>
    </form>
    {error && <p role="alert" className="status status--down">{error}</p>}
    {result && <div className="planning-simulator__result" role="region" aria-label="Resultado da simulação" aria-live="polite">
      <p className="meta">Base de {formatDate(result.asOf)} · {result.scopeKind === 'all' ? 'Consolidado' : result.accountName ?? 'Conta selecionada'} · {result.displayedMonths} meses exibidos de projeção.</p>
      {result.termMonths > result.displayedMonths && <p className="notice">O prazo de {result.termMonths} meses excede o horizonte da projeção. O total inclui todas as parcelas e o fluxo exibe somente os primeiros {result.displayedMonths} meses.</p>}
      {result.newTotal !== null && <p>Total da hipótese: <strong>{money(result.newTotal)}</strong>{result.currentTotal !== null && <> · Total das parcelas atuais: <strong>{money(result.currentTotal)}</strong></>}</p>}
      {result.months.some(month => !month.complete) && <p className="notice">Há meses com cobertura parcial ou ajuste incompatível com as obrigações da base. O saldo simulado fica indisponível desses meses em diante.</p>}
      <p className="meta">A comparação considera fechamentos mensais. O saldo negativo de uma conta é um indicador da pressão sobre o cheque especial. As datas de recuperação dependem dos eventos diários.</p>
      <div className="planning-table-wrap" tabIndex={0} role="region" aria-label="Comparação mensal"><table className="planning-table">
        <thead><tr><th>Competência</th><th>Variação no caixa</th>{result.kind !== 'debt' && <th>Consumo base → simulado</th>}<th>Fechamento base</th><th>Fechamento simulado</th>{result.scopeKind !== 'all' && <th>Saldo negativo base → simulado</th>}</tr></thead>
        <tbody>{result.months.map(month => <tr key={month.competence}><th scope="row">{month.competence}</th><td>{money(month.cashDelta)}</td>{result.kind !== 'debt' && <td>{money(month.baseConsumption)} → {money(month.simulatedConsumption)}{month.budgetTarget !== null && <small className="meta"> · Meta {money(month.budgetTarget)}</small>}</td>}<td>{money(month.baseClosing)}</td><td>{money(month.simulatedClosing)}</td>{result.scopeKind !== 'all' && <td>{money(month.baseOverdraftUsed)} → {money(month.simulatedOverdraftUsed)}</td>}</tr>)}</tbody>
      </table></div>
    </div>}
  </details>
}
