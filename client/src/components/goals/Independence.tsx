import { useCallback, type ReactNode } from 'react'
import { getIndependence, type Independence as IndependenceData, type IndependenceState } from '../../api/netWorth'
import { formatMonthYear } from '../../dates'
import { formatBrlDecimal, formatDate } from '../../money'
import { useLoad } from '../overview/useLoad'
import { Tag } from '../ui/Tag'
import { independenceBlocker, independenceCaveats } from './netWorthText'

const decimal = (value: string) => value.replace('.', ',')
const months = (value: string) => `${decimal(value)} ${value === '1.0' ? 'mês' : 'meses'}`
const monthName = (competence: string) => formatMonthYear(`${competence}-01`)

/** Liberdade financeira (FINUX-66): quanto das despesas essenciais entra sem trabalho e por quantos meses o dinheiro das contas pessoais as pagaria. Percentuais, meses e somas vêm do servidor. */
export function Independence({ workspaceId, refreshKey, onChooseCategories }: { workspaceId: string; refreshKey: string; onChooseCategories?: () => void }) {
  const { load, previous, retry } = useLoad(`${workspaceId}|${refreshKey}`, useCallback((signal: AbortSignal) => getIndependence(workspaceId, signal), [workspaceId]))
  const data = load.state === 'loaded' ? load.data : previous
  return <section className="independence" aria-labelledby="independence-title"><h3 id="independence-title">Liberdade financeira</h3>
    {load.state === 'error' && <div className="status status--down" role="alert"><p>Não foi possível carregar estes indicadores agora.</p><button type="button" onClick={retry}>Tentar de novo</button></div>}
    {!data && load.state === 'loading' && <p className="status status--pending" role="status">Carregando indicadores…</p>}
    {data && <Indicators data={data} onChooseCategories={onChooseCategories} />}
  </section>
}

function Indicators({ data, onChooseCategories }: { data: IndependenceData; onChooseCategories?: () => void }) {
  const { income, runway, essentialAverage } = data
  const period = `${monthName(data.from)} a ${monthName(data.through)}`
  const essentials = essentialAverage && `Despesas essenciais: ${formatBrlDecimal(essentialAverage)} por mês.`
  const noOwnMoney = runway.available !== null && (runway.available.startsWith('-') || runway.available === '0.00')
  return <>
    <p className="meta">Só contas pessoais. As médias usam os três últimos meses fechados: {period}.</p>
    <div className="net-worth__sides">
      <Indicator title="Essenciais pagas sem o seu trabalho" value={income.coveragePercent && `${decimal(income.coveragePercent)}%`} state={income.state} reasons={income.reasons}>
        {income.monthlyAverage && <p>Renda independente: {formatBrlDecimal(income.monthlyAverage)} por mês.</p>}
        {essentials && <p>{essentials}</p>}
        {income.monthlyGap && <p>{income.monthlyGap === '0.00' ? 'Essa renda cobre todas as despesas essenciais.' : `Faltam ${formatBrlDecimal(income.monthlyGap)} por mês para cobrir tudo.`}</p>}
        {income.months.length > 0 && <details><summary>Meses e categorias</summary>
          <ul className="net-worth__lines">{income.months.map(month => <Line key={month.competence} name={monthName(month.competence)} value={month.total} />)}</ul>
          {income.sources.length > 0 ? <><h5>Total por categoria nos três meses</h5><ul className="net-worth__lines">{income.sources.map(source => <Line key={source.name} name={source.name} value={source.total} />)}</ul></>
            : <p className="meta">As categorias marcadas não tiveram entradas nesses meses.</p>}</details>}
      </Indicator>
      <Indicator title="Tempo que o seu dinheiro pagaria as essenciais" value={runway.months && months(runway.months)} state={runway.state} reasons={runway.reasons}>
        {runway.available && <p>Saldo somado das contas pessoais em {formatDate(data.asOf)}: {formatBrlDecimal(runway.available)}.</p>}
        {noOwnMoney && <p>Hoje não há dinheiro próprio disponível: o limite do cheque especial não conta.</p>}
        {essentials && <p>{essentials}</p>}
      </Indicator>
    </div>
    <details className="independence__rules"><summary>Como estes números são calculados</summary><ul>
      <li>Renda independente é a que entra sem o seu trabalho, como aluguel e rendimentos. Só contam as categorias de receita que você marcar.</li>
      <li>Entradas da PJ, estornos e entradas que não são receita ficam de fora.</li>
      <li>O tempo considera só o saldo das contas pessoais. Bens, investimentos, conta PJ e limite do banco não entram, e as faturas e dívidas em aberto não são descontadas.</li>
      <li>Rendimentos futuros e inflação não são estimados.</li></ul></details>
    {onChooseCategories && <button type="button" className="button--link" onClick={onChooseCategories}>Escolher as categorias que contam</button>}
  </>
}

function Indicator({ title, value, state, reasons, children }: { title: string; value: string | null; state: IndependenceState; reasons: string[]; children: ReactNode }) {
  return <section className="card" aria-label={title}><h4>{title}</h4>
    <p className="net-worth__amount"><span data-unavailable={value === null || undefined}>{value ?? 'Indisponível'}</span>{state === 'Partial' && <Tag tone="warning">Parcial</Tag>}</p>
    {value === null && <p>{independenceBlocker(reasons)}</p>}
    {children}
    {value !== null && independenceCaveats(reasons).map(caveat => <p key={caveat} className="meta">{caveat}</p>)}
  </section>
}

const Line = ({ name, value }: { name: string; value: string }) => <li><div><span>{name}</span></div><span className="net-worth__value">{formatBrlDecimal(value)}</span></li>
