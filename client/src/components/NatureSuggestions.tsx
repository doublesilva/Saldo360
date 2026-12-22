import { useState } from 'react'
import { confirmNatureSuggestion, type NatureSuggestion } from '../api/pluggyAutomation'
import { expenseNatureLabels } from '../api/expenseNature'
import { toUserMessage } from '../api/apiErrors'
import { formatBrlDecimal, formatDate } from '../money'

const plural = (count: number, one: string, many: string) => `${count} ${count === 1 ? one : many}`

/** O porquê da sugestão, em uma frase. */
function evidence(suggestion: NatureSuggestion): string {
  const label = expenseNatureLabels[suggestion.nature]
  if (suggestion.basis === 'ConfirmedHistory')
    return `Você já classificou ${plural(suggestion.occurrences, 'despesa igual', 'despesas iguais')} como ${label}.`
  const range = suggestion.minAmount === suggestion.maxAmount ? `sempre de ${formatBrlDecimal(suggestion.minAmount)}` : `de ${formatBrlDecimal(suggestion.minAmount)} a ${formatBrlDecimal(suggestion.maxAmount)}`
  return suggestion.basis === 'MonthlyRepetition'
    ? `Cobrada uma vez por mês em ${suggestion.months} meses, ${range}.`
    : `${suggestion.occurrences} compras em ${suggestion.months} meses, ${range}.`
}

/** Sugestões de tipo (FINUX-62): cada uma mostra a evidência e os lançamentos que mudam. Nada vale antes da confirmação. */
export function NatureSuggestions({ workspaceId, suggestions, from, to, onConfirmed }: {
  workspaceId: string; suggestions: NatureSuggestion[]; from: string; to: string; onConfirmed: (message: string) => void
}) {
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState<{ key: string; text: string } | null>(null)

  const confirm = async (key: string, suggestion: NatureSuggestion) => {
    if (busy !== null) return
    setBusy(key); setError(null)
    try {
      const count = await confirmNatureSuggestion(workspaceId, suggestion.records.map(record => record.recordId), suggestion.nature, from, to)
      onConfirmed(`${suggestion.description}: ${plural(count, 'despesa classificada', 'despesas classificadas')} como ${expenseNatureLabels[suggestion.nature]}.`)
    } catch (cause) {
      setError({ key, text: toUserMessage(cause) })
    } finally { setBusy(null) }
  }

  return <section className="nature-suggestions" aria-labelledby="nature-suggestions-title">
    <h4 id="nature-suggestions-title">Sugestões de tipo</h4>
    <p className="meta">Pelo histórico dos últimos meses. Só valem depois que você confirma; as confirmadas como Fixa passam a contar na meta de despesas fixas. Se não concordar, escolha o tipo na lista abaixo.</p>
    <ul className="classification-review">
      {suggestions.map(suggestion => {
        const key = suggestion.records[0].recordId
        const label = expenseNatureLabels[suggestion.nature]
        const count = suggestion.records.length
        return <li key={key} className="classification-review__item">
          <div className="classification-review__main"><strong>{suggestion.description}</strong><span>Sugestão: {label}</span></div>
          <p className="meta">{suggestion.cardName ? `Cartão ${suggestion.cardName}` : suggestion.accountName ? `Conta ${suggestion.accountName}` : 'Conta'} · {evidence(suggestion)}</p>
          <details>
            <summary>{count === 1 ? 'Ver a despesa que muda' : `Ver as ${count} despesas que mudam`} · {formatBrlDecimal(suggestion.amount)}</summary>
            <ul>{suggestion.records.map(record => <li key={record.recordId}>{formatDate(record.date)} · {record.description} · {formatBrlDecimal(record.amount)}</li>)}</ul>
          </details>
          <button type="button" disabled={busy !== null} aria-label={`Confirmar ${suggestion.description} como ${label}`} onClick={() => void confirm(key, suggestion)}>
            {busy === key ? 'Salvando…' : `Confirmar como ${label}`}</button>
          {error?.key === key && <p role="alert" className="field-error">{error.text}</p>}
        </li>
      })}
    </ul>
  </section>
}
