import { useId, useState, type FormEvent } from 'react'
import { formatBrlDecimal, formatDate } from '../money'
import { decimalText, financialPosition, nonNegativeCents } from './netPosition'
import './FinancialPosition.css'

interface Position { date: string; assets: bigint; debts: bigint; essentials: bigint | null; income: bigint | null }
const money = (value: bigint) => formatBrlDecimal(decimalText(value))
const pt = (value: string) => value.replace('.', ',')

export function FinancialPosition({ asOf }: { asOf: string }) {
  const id = useId()
  const [points, setPoints] = useState<Position[]>([])
  const [error, setError] = useState<string | null>(null)

  function add(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const text = (key: string) => String(fields.get(key) ?? '')
    const optionalAmount = (key: string) => text(key).trim() === '' ? null : nonNegativeCents(text(key))
    try {
      const date = text('date')
      if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) throw new Error('Informe a data de referência.')
      const assets = nonNegativeCents(text('cash')) + nonNegativeCents(text('assets'))
      const debts = nonNegativeCents(text('debts'))
      const essentials = optionalAmount('essentials')
      const income = optionalAmount('income')
      financialPosition(assets, debts, essentials, income)
      setPoints(current => [...current.filter(point => point.date !== date), { date, assets, debts, essentials, income }].sort((a, b) => a.date.localeCompare(b.date)))
      setError(null)
    } catch (failure) { setError(failure instanceof Error ? failure.message : 'Confira os dados da avaliação.') }
  }

  const latest = points.at(-1)
  const result = latest ? financialPosition(latest.assets, latest.debts, latest.essentials, latest.income) : null
  return <details className="planning-simulator financial-position">
    <summary>Planejar patrimônio e renda independente</summary>
    <form onSubmit={add}>
      <fieldset>
        <legend>Avaliação pessoal por data</legend>
        <p className="meta">Informe valores da mesma data e do mesmo patrimônio pessoal. As avaliações ficam nesta tela enquanto ela estiver aberta. Registre outra data para comparar a evolução.</p>
        <div className="form-row">
          <label>Data da avaliação<input name="date" type="date" defaultValue={asOf} required /></label>
          <label>Dinheiro disponível<input name="cash" inputMode="decimal" required /></label>
          <label>Demais ativos na data<input name="assets" inputMode="decimal" required /></label>
          <label>Saldo devedor total<input name="debts" inputMode="decimal" required /></label>
          <label>Despesa essencial mensal<input name="essentials" inputMode="decimal" /></label>
          <label>Renda líquida mensal recorrente independente do trabalho<input name="income" inputMode="decimal" /></label>
        </div>
        <p className="meta">Avalie os demais ativos na data informada. Inclua dívidas e faturas em aberto pelo saldo devido e conte cada ativo e passivo uma vez. Preencha zero quando confirmado.</p>
        <button type="submit" className="button--primary">Comparar avaliação</button>
      </fieldset>
    </form>
    {error && <p role="alert">{error}</p>}
    {latest && result && <section className="planning-simulator__result" aria-labelledby={id} aria-live="polite">
      <h4 id={id}>Indicadores informados em {formatDate(latest.date)}</h4>
      <div className="planning-table-wrap" role="region" aria-label="Histórico das avaliações" tabIndex={0}><table className="planning-table">
        <thead><tr><th>Data</th><th>Ativos</th><th>Passivos</th><th>Patrimônio líquido</th></tr></thead>
        <tbody>{points.map(point => <tr key={point.date}><th scope="row">{formatDate(point.date)}</th><td>{money(point.assets)}</td><td>{money(point.debts)}</td><td>{money(point.assets - point.debts)}</td></tr>)}</tbody>
      </table></div>
      <p>Cobertura das despesas essenciais pela renda independente: {result.independentCoverage === null ? 'Indisponível' : `${pt(result.independentCoverage)}%`}{result.independentGap !== null && ` · Diferença mensal a cobrir: ${money(result.independentGap)}`}</p>
      <p className="meta">A cobertura usa as despesas e a renda informadas para esta data. Rendimentos futuros e variações dos ativos ficam fora do cálculo.</p>
    </section>}
  </details>
}
