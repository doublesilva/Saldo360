import { useCallback } from 'react'
import { getBudgetOutside, type BudgetOutside, type BudgetOutsideItem } from '../../api/overview'
import { formatDate } from '../../money'
import { OperationalError, OperationalLoading } from '../OperationalFeedback'
import { money, monthTitle } from './overviewText'
import { useLoad } from './useLoad'

// Detalhamento inline da linha "Despesas fora dos cartões" (só carrega ao expandir), no mesmo formato do detalhamento dos cartões. Itens, estados e totais vêm do servidor, na mesma base de
// `pfBudgetControl.outsideCards.projected`: nada é somado aqui. Pagamentos de fatura e transferências entre contas próprias não aparecem (não são consumo novo).

const stateText: Record<BudgetOutsideItem['state'], string> = { Realized: 'Paga', Pending: 'Prevista', Overdue: 'Vencida', BankScheduled: 'Agendada no banco' }
const notes: Record<string, string> = { OfficialTotalUnavailable: 'Detalhamento parcial: não foi possível conferir com o total do orçamento.' }
const day = (iso: string) => formatDate(iso).slice(0, 5)
const walletIcon = <svg className="ov-icon" viewBox="0 0 16 16" aria-hidden="true"><path d="M13 5.5V4a1.5 1.5 0 0 0-1.5-1.5h-8A1.5 1.5 0 0 0 2 4v8a1.5 1.5 0 0 0 1.5 1.5h8A1.5 1.5 0 0 0 13 12v-1.5" /><path d="M14.25 5.5H10.5a2.5 2.5 0 0 0 0 5h3.75z" /></svg>

function Body({ data, competence }: { data: BudgetOutside; competence: string }) {
  const month = monthTitle(competence).split(' de ')[0].toLowerCase()
  return <>
    <p className="ov-cardrows__head"><strong>Despesas de {month}</strong><span>{data.items.length} {data.items.length === 1 ? 'despesa' : 'despesas'}</span></p>
    <dl className="ov-catfc__parts" aria-label="Totais das despesas fora dos cartões">
      <div><dt>Pagas</dt><dd className="ov-mono">{money(data.realized)}</dd></div>
      <div><dt>A pagar</dt><dd className="ov-mono">{money(data.committed)}</dd></div>
    </dl>
    {data.items.length === 0 ? <p className="ov-meta">Nenhuma despesa fora dos cartões nesta competência.</p> : <ul className="ov-cardrows" aria-label={`Despesas fora dos cartões de ${month}`}>{data.items.map(item => <li key={item.key}>
      <div className="ov-cardrows__button" aria-label={`${item.description}, ${money(item.amount)}, ${stateText[item.state].toLowerCase()} em ${day(item.date)}`}>
        <span className="ov-cardrows__icon">{walletIcon}</span>
        <span className="ov-cardrows__main"><strong>{item.description}</strong>
          <small><span className={`ov-cardrows__state${item.state === 'Overdue' || item.state === 'BankScheduled' ? ' ov-cardrows__state--warn' : ''}`}>{stateText[item.state]}</span> · {day(item.date)}{item.category ? ` · ${item.category}` : ''}</small></span>
        <span className="ov-mono ov-cardrows__amount">{money(item.amount)}</span></div></li>)}</ul>}
    {data.reasons.includes('UnexplainedDifference') && <p className="ov-note" role="status">Detalhamento parcial: o total oficial das despesas fora dos cartões é {money(data.official)}.</p>}
    {data.reasons.filter(reason => notes[reason]).map(reason => <p key={reason} className="ov-note" role="status">{notes[reason]}</p>)}
  </>
}

export function OverviewBudgetOutsideDetails({ workspaceId, competence, id }: { workspaceId: string; competence: string; id: string }) {
  const { load, retry } = useLoad(`${workspaceId}|${competence}`, useCallback((signal: AbortSignal) => getBudgetOutside(workspaceId, competence, signal), [workspaceId, competence]))
  return <div id={id} className="ov-cardrows__panel">
    {load.state === 'loaded' ? <Body data={load.data} competence={competence} />
      : load.state === 'error' ? <OperationalError error={load.error} onRetry={retry} retryLabel="Recarregar" /> : <OperationalLoading>Carregando as despesas…</OperationalLoading>}
  </div>
}
