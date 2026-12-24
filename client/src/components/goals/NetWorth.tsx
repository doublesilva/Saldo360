import { useCallback, useState } from 'react'
import { getNetWorth, type NetWorthLine, type NetWorthMonth } from '../../api/netWorth'
import { toUserMessage } from '../../api/apiErrors'
import { formatMonthYear } from '../../dates'
import { formatBrlDecimal, formatDate } from '../../money'
import { FinancialAmount } from '../FinancialAmount'
import { useLoad } from '../overview/useLoad'
import { PageHeader } from '../ui/PageHeader'
import { Tag } from '../ui/Tag'
import { AssetPanel } from './AssetPanel'
import { Independence } from './Independence'
import { gapText, lineKind, lineSource, needsDebt } from './netWorthText'
import '../../Goals.css'

/**
 * Patrimônio líquido (FINUX-66): o que se tem menos o que se deve, com data e origem em cada linha. Contas, cartões, dívidas e imposto entram sozinhos; só bens são cadastrados aqui,
 * para que nada seja contado duas vezes. Os totais vêm do servidor.
 */
export function NetWorth({ workspaceId, refreshKey = 0, onRegisterDebt, onChooseCategories }: { workspaceId: string; refreshKey?: number; onRegisterDebt: () => void; onChooseCategories?: () => void }) {
  const { load, previous, retry } = useLoad(`${workspaceId}|${refreshKey}`, useCallback((signal: AbortSignal) => getNetWorth(workspaceId, signal), [workspaceId]))
  const [panel, setPanel] = useState<string | null>(null) // null: fechado; 'new': cadastrar; um identificador: o bem aberto
  const close = useCallback(() => setPanel(null), [])
  const data = load.state === 'loaded' ? load.data : previous
  const open = data?.assets.find(asset => asset.id === panel)
  const add = <button type="button" className="button--primary" aria-haspopup="dialog" onClick={() => setPanel('new')}>Cadastrar bem</button>

  if (!data) return load.state === 'error'
    ? <div className="status status--down" role="alert"><p>{toUserMessage(load.error)}</p><button type="button" onClick={retry}>Tentar de novo</button></div>
    : <p className="status status--pending" role="status">Carregando patrimônio…</p>
  const { current, history } = data
  return <section className="net-worth" aria-labelledby="net-worth-title">
    <PageHeader label="Patrimônio" primary={add} context={<h2 id="net-worth-title">Patrimônio líquido</h2>} />
    {load.state === 'error' && <p className="status status--down" role="alert">{toUserMessage(load.error)}</p>}
    <div className="card net-worth__total">
      <p className="meta">O que você tem menos o que deve, em {formatDate(data.asOf)}, somando as contas pessoais e da PJ.</p>
      <p className="net-worth__amount"><FinancialAmount as="span" value={current?.net ?? null} />{data.state === 'Partial' && <Tag tone="warning">Parcial</Tag>}</p>
      {current ? <dl><div><dt>O que você tem</dt><dd>{formatBrlDecimal(current.assets)}</dd></div><div><dt>O que você deve</dt><dd>{formatBrlDecimal(current.liabilities)}</dd></div></dl>
        : <p>Ainda não há conta com saldo nem bem avaliado. Cadastre um bem ou informe o saldo inicial de uma conta.</p>}
    </div>
    {current && current.gaps.length > 0 && <section className="notice notice--warning" aria-labelledby="net-worth-gaps"><h3 id="net-worth-gaps">O que falta para o total ser completo</h3>
      <ul>{current.gaps.map((gap, index) => <li key={index}>{gapText(gap)}</li>)}</ul>
      {current.gaps.some(needsDebt) && <button type="button" className="button--link" onClick={onRegisterDebt}>Abrir Dívidas</button>}</section>}
    {current && <div className="net-worth__sides"><Side title="O que você tem" lines={current.assetLines} empty="Nenhum saldo positivo nem bem avaliado." onOpen={setPanel} />
      <Side title="O que você deve" lines={current.liabilityLines} empty="Nenhuma fatura, dívida ou cheque especial em aberto." /></div>}
    <Independence workspaceId={workspaceId} refreshKey={String(refreshKey)} onChooseCategories={onChooseCategories} />
    <section aria-labelledby="net-worth-history"><h3 id="net-worth-history">Mês a mês</h3>
      <p className="meta">O mês em andamento é recalculado a cada leitura. Quando ele termina, o resultado fica guardado e não muda mais. Meses anteriores ao início do acompanhamento não são estimados.</p>
      {current || history.length > 0 ? <ul className="net-worth__months">{[...(current ? [current] : []), ...history].map(month => <Month key={month.competence} month={month} />)}</ul> : <p>Nenhum mês guardado ainda.</p>}</section>
    {(panel === 'new' || open) && <AssetPanel key={panel} workspaceId={workspaceId} asset={open} onClose={close} onChanged={done => { if (done) close(); retry() }} />}
  </section>
}

function Side({ title, lines, empty, onOpen }: { title: string; lines: NetWorthLine[]; empty: string; onOpen?: (assetId: string) => void }) {
  return <section className="card" aria-label={title}><h3>{title}</h3>{lines.length === 0 ? <p className="meta">{empty}</p> : <Lines lines={lines} onOpen={onOpen} />}</section>
}

function Lines({ lines, onOpen }: { lines: NetWorthLine[]; onOpen?: (assetId: string) => void }) {
  return <ul className="net-worth__lines">{lines.map((line, index) => { const { assetId } = line
    return <li key={index}><div>{assetId && onOpen ? <button type="button" className="button--link" aria-haspopup="dialog" onClick={() => onOpen(assetId)}>{line.name}</button> : <span>{line.name}</span>}
      <small>{lineKind(line)} · {lineSource(line)}</small>{line.isOld && <Tag tone="warning">{line.kind === 'Debt' ? 'Saldo' : 'Avaliação'} com mais de 12 meses</Tag>}</div><span className="net-worth__value">{formatBrlDecimal(line.amount)}</span></li> })}</ul>
}

function Month({ month }: { month: NetWorthMonth }) {
  return <li><details><summary><span>{formatMonthYear(`${month.competence}-01`)}{month.isCurrent && ' (em andamento)'}{month.state === 'Partial' && ' · Parcial'}</span><span className="net-worth__value">{formatBrlDecimal(month.net)}</span></summary>
    <p className="meta">Posição de {formatDate(month.referenceDate)}: {formatBrlDecimal(month.assets)} que você {month.isCurrent ? 'tem' : 'tinha'} menos {formatBrlDecimal(month.liabilities)} que {month.isCurrent ? 'deve' : 'devia'}.</p>
    {month.isCurrent ? null : <><h4>Tinha</h4><Lines lines={month.assetLines} /><h4>Devia</h4>{month.liabilityLines.length ? <Lines lines={month.liabilityLines} /> : <p className="meta">Nada em aberto.</p>}
      {month.gaps.length > 0 && <><h4>Faltava</h4><ul>{month.gaps.map((gap, index) => <li key={index}>{gapText(gap)}</li>)}</ul></>}</>}</details></li>
}
