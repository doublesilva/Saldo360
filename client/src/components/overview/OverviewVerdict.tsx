import type { ReactNode } from 'react'
import type { DashboardOverview } from '../../api/overview'
import { formatDate } from '../../money'
import { FinancialAmount } from '../FinancialAmount'
import { Icon } from '../Icon'
import { Tag } from '../ui/Tag'
import { IndicatorItems } from './IndicatorItems'
import { indicatorIntro } from './indicatorIntro'
import type { Go } from './Overview'
import { LoadingNote, TextReserve } from './OverviewSkeleton'
import { MissingRateNote } from './MissingRateNote'
import { overdraftCostDetail, verdictText } from './decisionText'
import { availabilityReason, sentence, verdictTone } from './verdictFacts'

/**
 * FINUX-54: "como estou?" no topo do computador, sem abrir nada. É o mesmo veredito do servidor que o celular mostra em "Hoje"; o que está aqui (menor saldo, custo do cheque especial e
 * disponível para gastar) não se repete nos blocos de baixo.
 */
export function OverviewVerdict({ data, loading, competence, onNavigate }: { data: DashboardOverview | null; loading: boolean; competence: string; onNavigate: Go }) {
  const decision = data?.decision ?? null
  const verdict = decision?.verdict ?? null
  const consolidated = (data?.scopeKind ?? decision?.context.scopeKind) === 'all'
  const said = verdict ? verdictText(verdict, consolidated) : null
  const pending = loading && !decision
  const color = verdict ? verdictTone[verdict.state] ?? '' : ''
  // Com risco ou sem resposta, a explicação diz o déficit ou o motivo; nos demais estados ela repetiria o menor saldo mostrado ao lado.
  const explanation = verdict && (verdict.state === 'Insufficient' || verdict.state === 'Unavailable') ? said?.impact : null
  const minimum = verdict?.minimumBalance ?? decision?.coverage.minimumBalance ?? null
  const cost = decision?.overdraftCost ?? null
  const own = decision?.safeMargin.ownFundsAmount ?? null

  return <section className="ov-card ov-verdict" aria-labelledby="ov-verdict-title" aria-busy={pending || undefined}>
    <div className="ov-verdict__answer">
      <div className="ov-verdict__head"><h3 id="ov-verdict-title" className="ov-label">Situação do mês</h3>{verdict?.quality === 'Preliminary' && <Tag tone="warning">Preliminar</Tag>}</div>
      {pending ? <><LoadingNote>Carregando a situação do mês</LoadingNote><TextReserve className="ov-verdict__label" like="Depende de crédito" /><TextReserve className="ov-meta" like="Os pagamentos dependem do cheque especial." /></> : <>
        <p className={`ov-verdict__label ${color}`}>{verdict && verdict.state !== 'Covered' && verdict.state !== 'Unavailable' && <Icon name="alert" />}{said?.label ?? 'Dados insuficientes'}</p>
        {said && <p>{said.title}</p>}
        {explanation && <p className="ov-meta">{explanation}</p>}
        {said?.withoutInferred && <p className="ov-meta">{said.withoutInferred}</p>}
        <button type="button" className="ov-link" onClick={() => onNavigate('calendar', { month: competence, calendarAccount: data?.scopeAccountId ?? 'todas' })}>Ver na Agenda ›</button>
      </>}
    </div>
    <dl className="ov-verdict__facts">
      <Fact label="Menor saldo previsto" loading={pending} value={minimum} note={[verdict?.minimumDate && `em ${formatDate(verdict.minimumDate)}`, consolidated && verdict?.accountName].filter(Boolean).join(' · ')} items="MinimumBalance" />
      {(cost || pending) && <Fact label="Juros e IOF no mês" loading={pending} value={cost?.total ?? null} empty="Não estimado" note={cost && (cost.total !== null ? sentence(overdraftCostDetail(cost)) : <MissingRateNote cost={cost} />)} items="OverdraftCost" />}
      <Fact label="Disponível para gastar à vista" loading={pending} value={own} note={own === null && decision ? availabilityReason(decision) : null} items="OwnFunds" />
    </dl>
  </section>
}

function Fact({ label, value, note, loading, empty = 'Indisponível', items }: { label: string; value: string | null; note?: ReactNode; loading: boolean; empty?: string; items: string }) {
  return <div>
    <dt>{label}</dt>
    {loading ? <><dd><TextReserve className="ov-verdict__value" like="R$ 00.000,00" /></dd><dd><TextReserve className="ov-meta" like="em 00/00/0000" /></dd></> : <>
      {value === null ? <dd className="ov-verdict__value ov-muted">{empty}</dd> : <FinancialAmount as="dd" className="ov-verdict__value" value={value} />}
      {note && <dd className="ov-meta">{note}</dd>}
      {value !== null && <dd><IndicatorItems code={items} label={label} intro={indicatorIntro[items]} /></dd>}
    </>}
  </div>
}
