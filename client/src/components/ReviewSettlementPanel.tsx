import { useEffect, useState } from 'react'
import { listReviewCandidates, settleReview, type ReviewCandidate } from '../api/recurrences'
import { formatBrlDecimal, formatBrlExact, formatDate } from '../money'

type Load = { kind: 'loading' } | { kind: 'loaded'; items: ReviewCandidate[] } | { kind: 'error'; message: string }

/**
 * Competência fechada "a revisar": o motor não achou par seguro (descrição diferente, juros, atraso). O usuário escolhe a movimentação que pagou a despesa;
 * só o vínculo é gravado (a movimentação e o valor-base não mudam) e ele pode ser desfeito.
 */
export function ReviewSettlementPanel({ workspaceId, recurrenceId, competence, description, amount, onSettled, onCancel }: {
  workspaceId: string
  recurrenceId: string
  /** yyyy-MM */
  competence: string
  description: string
  amount: string
  onSettled: () => void
  onCancel: () => void
}) {
  const [state, setState] = useState<Load>({ kind: 'loading' })
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    listReviewCandidates(workspaceId, recurrenceId, competence, controller.signal)
      .then((items) => { if (!controller.signal.aborted) setState({ kind: 'loaded', items }) })
      .catch((e: unknown) => { if (!controller.signal.aborted) setState({ kind: 'error', message: e instanceof Error ? e.message : 'Falha ao carregar.' }) })
    return () => controller.abort()
  }, [workspaceId, recurrenceId, competence])

  const settle = async (candidate: ReviewCandidate) => {
    if (!window.confirm(`Marcar ${description} de ${competence.slice(5)}/${competence.slice(0, 4)} (${formatBrlExact(amount)}) como paga pela movimentação de ${formatBrlExact(candidate.amount)} em ${formatDate(candidate.date)}? Nenhuma despesa nova é criada.`)) return
    setBusy(candidate.transactionId); setError(null)
    try { await settleReview(workspaceId, recurrenceId, competence, candidate.transactionId); onSettled() }
    catch (e: unknown) { setError(e instanceof Error ? e.message : 'Não foi possível marcar como paga.'); setBusy(null) }
  }

  return (
    <section aria-label="Marcar como paga por uma movimentação">
      <p className="notice">Movimentações compatíveis com {competence.slice(5)}/{competence.slice(0, 4)}. As da conta da despesa aparecem primeiro; a despesa pode ter sido paga por outra conta, como uma conta já encerrada. Escolha a que pagou esta despesa: nenhuma despesa nova é criada e o vínculo pode ser desfeito.</p>
      {state.kind === 'loading' && <p className="status status--pending" role="status">Carregando movimentações…</p>}
      {state.kind === 'error' && <p className="status status--down" role="alert">{state.message}</p>}
      {state.kind === 'loaded' && state.items.length === 0 && <p className="notice">Nenhuma movimentação compatível encontrada (até 10 dias antes ou 20 depois do vencimento e valor a até 10% do previsto).</p>}
      {state.kind === 'loaded' && state.items.length > 0 && (
        <ul className="calendar-detail-candidates">
          {state.items.map((item) => (
            <li key={item.transactionId}>
              <span>{formatDate(item.date)} — {item.description} — {formatBrlDecimal(item.amount)} · {item.accountName}</span>
              <button type="button" onClick={() => void settle(item)} disabled={busy !== null}>{busy === item.transactionId ? 'Marcando…' : 'Foi este'}</button>
            </li>
          ))}
        </ul>
      )}
      {error && <p className="field-error" role="alert">{error}</p>}
      <div className="form__actions"><button type="button" onClick={onCancel} disabled={busy !== null}>Voltar</button></div>
    </section>
  )
}
