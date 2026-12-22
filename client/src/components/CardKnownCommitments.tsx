import { useEffect, useState } from 'react'
import { getCardPortfolio, invoiceKey, invoiceStatusText, isProjectedInvoice, type CardPortfolioItem } from '../api/creditCards'
import { formatMonthYear } from '../dates'
import { formatBrlDecimal, formatDate } from '../money'

const obligationCount = ({ month, card }: { month: string; card: CardPortfolioItem }) =>
  (card.invoices?.reduce((n, i) => n + i.installmentCount, 0) ?? 0) + card.unlinkedObligations.filter(o => o.competence?.slice(0, 7) === month).length

/** Faturas e parcelas já conhecidas dos próximos seis meses. São seis leituras do resumo: só acontecem quando a seção é aberta. */
export function CardKnownCommitments({ workspaceId, cardId, month }: { workspaceId: string; cardId: string; month: string }) {
  const [result, setResult] = useState<{ key: string; rows: { month: string; card: CardPortfolioItem }[]; error: boolean } | null>(null)
  const [opened, setOpened] = useState(false)
  const key = `${workspaceId}|${cardId}|${month}`
  const rows = result?.key === key ? result.rows : []
  const error = result?.key === key && result.error
  useEffect(() => {
    if (!opened) return
    const controller = new AbortController()
    const months = Array.from({ length: 6 }, (_, index) => { const [y, m] = month.split('-').map(Number); const date = new Date(Date.UTC(y, m - 1 + index, 1)); return date.toISOString().slice(0, 7) })
    Promise.all(months.map(async value => ({ month: value, card: (await getCardPortfolio(workspaceId, value, controller.signal)).cards.find(c => c.cardId === cardId) })))
      .then(data => { if (data.some(r => !r.card)) throw new Error('Card unavailable'); if (!controller.signal.aborted) setResult({ key, rows: data as { month: string; card: CardPortfolioItem }[], error: false }) })
      .catch(() => { if (!controller.signal.aborted) setResult({ key, rows: [], error: true }) })
    return () => controller.abort()
  }, [workspaceId, cardId, month, key, opened])
  return <details><summary onClick={() => setOpened(true)}>Próximos seis meses: faturas e parcelas conhecidas</summary>{opened && <section aria-label="Próximos seis meses"><p className="meta">Faturas e parcelas ainda sem fatura, sem contar estimativas. Não é o que falta pagar nem o total fechado pelo banco.</p>
    {error && <p role="alert">Não foi possível carregar a composição.</p>}
    {result?.key !== key && <p role="status">Carregando composição…</p>}
    {rows.map(r => <details className="invoice-details" key={r.month} open={r.month === month}><summary>{formatMonthYear(`${r.month}-01`)} · Total conhecido {formatBrlDecimal(r.card.knownPeriodTotal)} · {obligationCount(r) > 0 && `${obligationCount(r)} ${obligationCount(r) === 1 ? 'compromisso' : 'compromissos'} · `}{r.card.incompleteDetailsCount || r.card.unassignedCompetenceCount ? "Dados parciais" : r.card.invoices?.some(isProjectedInvoice) ? "Fatura ainda projetada" : "Sem estimativa"}{r.card.unlinkedObligations.length > 0 && " · há item sem fatura"}</summary><p>Faturas, sem estimativas: {formatBrlDecimal(r.card.knownInvoiceTotal ?? r.card.invoiceTotal)} · Sem fatura: {formatBrlDecimal(r.card.unlinkedPeriodAmount)}</p>
      {r.card.unassignedCompetenceCount > 0 && <p role="status">Dados parciais: {r.card.unassignedCompetenceCount} compromisso(s) sem mês de fatura, não somados ao mês.</p>}
      {r.card.incompleteDetailsCount > 0 && <p role="status">Dados parciais: faltam detalhes de {r.card.incompleteDetailsCount} item(ns). Os valores conhecidos estão preservados.</p>}
      <p>Pagamentos registrados: {formatBrlDecimal(r.card.paidPeriodAmount)} · Falta pagar: {formatBrlDecimal(r.card.outstandingPeriodAmount)}{r.card.invoices?.some(i => i.provisional) && ' (com estimativas)'}{r.card.isArchived && ' · Cartão arquivado: histórico preservado'}</p>
      {r.card.invoices?.map(i => <div key={invoiceKey(i)}><p>{isProjectedInvoice(i) ? 'Fatura estimada' : 'Fatura registrada'} · vence {formatDate(i.dueDate)} · {invoiceStatusText(i)}</p><ul>{i.installments.map(p => <li key={p.installmentId}>{p.purchaseId === '00000000-0000-0000-0000-000000000000' ? 'Parcela importada vinculada' : 'Parcela de compra registrada'} — {p.purchaseDescription} · {p.installmentNumber ?? '?'}/{p.installmentCount ?? '?'} · {formatBrlDecimal(p.amount)}</li>)}</ul></div>)}
      <ul>{r.card.unlinkedObligations.map(o => <li key={o.id}>Importada — {o.description} · {o.number ?? '?'}/{o.count ?? '?'} · {formatBrlDecimal(o.amount)} · vencimento {o.dueDate ? formatDate(o.dueDate) : 'não informado'} · sem fatura{!o.competence && ' · mês da fatura desconhecido'}</li>)}</ul>
    </details>)}
  </section>}</details>
}
