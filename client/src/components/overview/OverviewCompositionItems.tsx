import { useCallback } from 'react'
import { getCompositionItems, type CompositionItem, type CompositionItems } from '../../api/overview'
import type { PlanActualScopeChoice } from '../../api/planActual'
import { formatDate } from '../../money'
import { OperationalError, OperationalLoading } from '../OperationalFeedback'
import { money } from './overviewText'
import { useLoad } from './useLoad'

// FINUX-17: os itens que formam uma parte da composição do fluxo de caixa (só carrega ao expandir): lançamentos e transferências do realizado; previsões, débitos agendados,
// faturas e estimativas do previsto. Itens, sinais e soma vêm do servidor, que confere a soma com o valor da parte: nada é somado aqui. Uma diferença aparece escrita,
// nunca é escondida, e o que é estimativa (juros do cheque especial, DAS, receita por horas, repasse projetado, fatura sem total do banco) leva o selo "Estimado".

const kindText: Record<string, string> = {
  Revenue: 'Receita', PjRepasse: 'Repasse da PJ', Expense: 'Despesa', Refund: 'Devolução', HistoricalInvoicePayment: 'Fatura anterior à importação',
  CardInvoicePayment: 'Fatura de cartão', Transfer: 'Transferência', Planned: 'Previsão', Recurrence: 'Recorrência', DebtInstallment: 'Parcela de dívida',
  BankScheduled: 'Agendado no banco', OverdraftCharge: 'Encargo do cheque especial', ProjectedTax: 'Imposto projetado', IncomeForecast: 'Receita estimada',
  ProjectedRepasse: 'Repasse projetado', PlannedRepasse: 'Repasse previsto', PlannedTransfer: 'Transferência prevista', CardInvoice: 'Fatura de cartão',
  CardInvoiceScheduled: 'Fatura agendada no banco', StartingBalance: 'Saldo de partida', NonRevenue: 'Entrada que não é receita', OverdraftDebited: 'Já debitado',
  OverdraftRegistered: 'Ainda não debitado', CardPurchase: 'Compra no cartão', CardAdjustment: 'Ajuste da fatura', CardPending: 'Cartão', InvoiceDifference: 'Fatura do banco',
  DebtPayment: 'Parcela de dívida', Financing: 'Financiamento', CardInstallment: 'Parcela de cartão', Adjustment: 'Ajuste',
}
const day = (iso: string) => formatDate(iso).slice(0, 5)

/** Compra no cartão, fatura e dívida dizem sempre de onde vêm: numa conta só, o cartão ainda precisa ser nomeado. */
const namesSource = new Set(['Transfer', 'PjRepasse', 'PlannedTransfer', 'PlannedRepasse', 'CardPurchase', 'CardAdjustment', 'CardPending', 'CardInstallment', 'InvoiceDifference'])

function Line({ item, showAccount }: { item: CompositionItem; showAccount: boolean }) {
  const where = showAccount || namesSource.has(item.kind) ? item.account : null
  const details = [kindText[item.kind] ?? item.kind, day(item.date), item.category, where].filter(Boolean).join(' · ')
  return <li className="ov-compitems__row">
    <span className="ov-compitems__main"><strong>{item.description}</strong><small>{item.estimated && <span className="ov-compitems__tag">Estimado</span>}{details}</small></span>
    <span className="ov-mono ov-compitems__amount">{money(item.amount)}</span>
  </li>
}

function Body({ data, label, consolidated, noun }: { data: CompositionItems; label: string; consolidated: boolean; noun: Noun }) {
  const count = data.items.length
  const estimates = data.items.filter(item => item.estimated).length
  const named = noun === 'indicador' ? 'o indicador' : 'a composição'
  return <>
    {count === 0 ? <p className="ov-meta">{data.official === null ? 'Este valor não pôde ser detalhado agora.' : 'Nenhum item neste mês.'}</p>
      : <ul className="ov-compitems__list" aria-label={`Itens de ${label.toLowerCase()}`}>{data.items.map(item => <Line key={item.key} item={item} showAccount={consolidated} />)}</ul>}
    <p className="ov-compitems__sum"><span>{count} {count === 1 ? 'item' : 'itens'} · soma</span><strong className="ov-mono">{money(data.total)}</strong></p>
    {data.reasons.includes('UnexplainedDifference') && data.official !== null
      ? <p className="ov-note" role="status">Os itens somam {money(data.total)}, mas {named} mostra {money(data.official)}: a diferença ainda não tem detalhamento.</p>
      : data.reasons.includes('OfficialTotalUnavailable') ? <p className="ov-note" role="status">Não foi possível conferir a soma com o valor {noun === 'indicador' ? 'do indicador' : 'da composição'} agora.</p>
        : count > 0 && <p className="ov-meta">A soma confere com o valor {noun === 'indicador' ? 'do indicador' : 'da composição'}.</p>}
    {estimates > 0 && <p className="ov-meta">{estimates === 1 ? 'Inclui 1 estimativa' : `Inclui ${estimates} estimativas`}: o valor pode mudar quando o dado real chegar.</p>}
  </>
}

/** O que a soma explica: uma parte da composição do caixa ou um indicador de decisão. */
type Noun = 'composição' | 'indicador'

export function OverviewCompositionItems({ id, workspaceId, competence, scope, code, label, consolidated, noun = 'composição' }: {
  id: string; workspaceId: string; competence: string; scope: PlanActualScopeChoice; code: string; label: string; consolidated: boolean; noun?: Noun
}) {
  const { load, retry } = useLoad(`${workspaceId}|${competence}|${scope.kind}:${scope.accountId ?? ''}|${code}`,
    useCallback((signal: AbortSignal) => getCompositionItems(workspaceId, competence, scope, code, signal), [workspaceId, competence, scope, code]))
  return <div id={id} className="ov-compitems">
    {load.state === 'loaded' ? <Body data={load.data} label={label} consolidated={consolidated} noun={noun} />
      : load.state === 'error' ? <OperationalError error={load.error} onRetry={retry} retryLabel="Recarregar os itens" /> : <OperationalLoading>Carregando os itens…</OperationalLoading>}
  </div>
}
