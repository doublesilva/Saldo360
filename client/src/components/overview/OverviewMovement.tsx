import type { DashboardOverview } from '../../api/overview'
import { isNegativeDecimal, subtractMoneyDecimal } from '../../money'
import type { PeriodKind } from './OverviewSummary'
import { FinancialAmount } from '../FinancialAmount'
import { Icon } from '../Icon'
import { IndicatorItems } from './IndicatorItems'
import { indicatorIntro } from './indicatorIntro'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { isPositiveAmount, isZeroAmount, periodRange } from './overviewText'

/**
 * Movimentação do mês: receitas (com o repasse da PJ separado das próprias) e consumo. O consumo é a perspectiva do orçamento (inclui compras no cartão), por isso não é chamado de
 * saída de caixa; entradas que não são receita (resgate, crédito para Pix) ficam à parte, fora da barra. Num mês futuro os valores são os previstos. A barra única divide receitas e consumo na
 * proporção entre eles; é só apoio visual, porque os dois valores estão escritos logo acima.
 * FINUX-10/21: é o resultado ORÇAMENTÁRIO (receitas menos consumo da competência), com nome, período e o valor do servidor, para não ser lido como o resultado de caixa do topo.
 * No mês corrente os valores são o realizado até hoje (`asOf`).
 */
export function OverviewMovement({ data, loading, competence, kind }: { data: DashboardOverview | null; loading: boolean; competence: string; kind: PeriodKind }) {
  const future = kind === 'Future'
  const budget = data?.monthlyResult?.budget ?? null
  const transfers = data?.transfers ?? null
  const income = (future ? budget?.projectedIncome : budget?.income) ?? null
  const consumption = (future ? budget?.projectedConsumption : budget?.consumption) ?? null
  const fromPj = !future && transfers?.state === 'Complete' && transfers.receivedFromPj && !isZeroAmount(transfers.receivedFromPj) ? transfers.receivedFromPj : null
  // O repasse já está dentro das receitas (contrato do servidor); a diferença exata, em texto decimal, são as receitas próprias.
  const own = fromPj && income !== null ? subtractMoneyDecimal(income, fromPj) : null
  const notIncome = !future && transfers?.nonRevenue && !isZeroAmount(transfers.nonRevenue) ? transfers.nonRevenue : null
  const result = (future ? budget?.projected : budget?.realized) ?? null
  const period = kind === 'Current' ? `${periodRange(competence, data?.asOf)} · realizado até hoje` : future ? `${periodRange(competence)} · previsto` : periodRange(competence)
  return <section className="ov-card ov-movement" aria-labelledby="ov-movement-title" aria-busy={loading || undefined}>
    <header className="ov-card__head"><div><h3 id="ov-movement-title" className="ov-card__title"><Icon name="swap" />Resultado orçamentário</h3>
      <p className="ov-meta">{period}</p></div></header>
    {loading ? <><LoadingNote>Carregando a movimentação</LoadingNote><Skeleton width="100%" height="1.4rem" /><Skeleton width="80%" height="1rem" /><Skeleton width="100%" height="1.4rem" /></> : <>
      <div className="ov-movement__totals">
        <Total side="in" label={future ? 'Receitas previstas' : 'Receitas recebidas'} value={income} items={future ? 'IncomePending' : 'IncomeRealized'} />
        <Total side="out" label={future ? 'Consumo previsto' : 'Consumo até hoje'} value={consumption} items={future ? 'ProjectedConsumption' : 'Consumption'} />
      </div>
      <Bar income={income} consumption={consumption} />
      {fromPj && <div role="group" aria-label="Composição das receitas">
        <Row label="Repasses da PJ" value={fromPj} />
        {own !== null && !isNegativeDecimal(own) && <Row label="Receitas próprias" value={own} />}
      </div>}
      <article className="ov-movement__result" aria-label="Receitas menos consumo">
        <p className="ov-movement__row"><span>Receitas menos consumo</span><FinancialAmount as="strong" value={result} signed tone={isPositiveAmount(result) ? 'income' : undefined} /></p>
        <p className="ov-meta">O de caixa usa a data em que o dinheiro sai da conta; este, a data da compra no cartão.</p>
      </article>
      {notIncome && <article className="ov-movement__other" aria-label="Entradas que não são receita"><Row label="Outras entradas (resgates, crédito para Pix)" value={notIncome} /></article>}
    </>}
  </section>
}

/** Compara dois valores conhecidos e não negativos (estornos podem deixar o consumo negativo); sem isso, ou com os dois zerados, não há proporção a mostrar. */
function Bar({ income, consumption }: { income: string | null; consumption: string | null }) {
  if (income === null || consumption === null || isNegativeDecimal(income) || isNegativeDecimal(consumption) || (isZeroAmount(income) && isZeroAmount(consumption))) return null
  return <div className="ov-movement__bar" aria-hidden="true">
    <span className="ov-movement__in" style={{ flexGrow: income }} /><span className="ov-movement__out" style={{ flexGrow: consumption }} />
  </div>
}

function Total({ side, label, value, items }: { side: 'in' | 'out'; label: string; value: string | null; items: string }) {
  return <article className="ov-movement__total" aria-label={label}>
    <p className="ov-movement__label"><i className={`ov-movement__${side}`} aria-hidden="true" />{label}</p>
    <FinancialAmount as="strong" value={value} tone={side === 'in' ? 'income' : undefined} />
    {value !== null && <IndicatorItems code={items} label={label} intro={indicatorIntro[items]} />}
  </article>
}

function Row({ label, value }: { label: string; value: string }) {
  return <p className="ov-movement__row"><span>{label}</span><FinancialAmount as="strong" value={value} /></p>
}
