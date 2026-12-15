import type { DashboardOverview } from '../../api/overview'
import { isNegativeDecimal, subtractMoneyDecimal } from '../../money'
import { FinancialAmount } from '../FinancialAmount'
import { Icon } from '../Icon'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { isZeroAmount } from './overviewText'

/**
 * Movimentação do mês: receitas (com o repasse da PJ separado das próprias) e consumo. O consumo é a perspectiva do orçamento (inclui compras no cartão), por isso não é chamado de
 * saída de caixa; entradas que não são receita (resgate, crédito para Pix) ficam à parte. Num mês futuro os valores são os previstos.
 */
export function OverviewMovement({ data, loading, future }: { data: DashboardOverview | null; loading: boolean; future: boolean }) {
  const budget = data?.monthlyResult?.budget ?? null
  const transfers = data?.transfers ?? null
  const income = (future ? budget?.projectedIncome : budget?.income) ?? null
  const consumption = (future ? budget?.projectedConsumption : budget?.consumption) ?? null
  const fromPj = !future && transfers?.state === 'Complete' && transfers.receivedFromPj && !isZeroAmount(transfers.receivedFromPj) ? transfers.receivedFromPj : null
  // O repasse já está dentro das receitas (contrato do servidor); a diferença exata, em texto decimal, são as receitas próprias.
  const own = fromPj && income !== null ? subtractMoneyDecimal(income, fromPj) : null
  const notIncome = !future && transfers?.nonRevenue && !isZeroAmount(transfers.nonRevenue) ? transfers.nonRevenue : null
  return <section className="ov-card ov-movement" aria-labelledby="ov-movement-title" aria-busy={loading || undefined}>
    <header className="ov-card__head"><h3 id="ov-movement-title" className="ov-card__title"><Icon name="swap" />Movimentação</h3></header>
    {loading ? <><LoadingNote>Carregando a movimentação</LoadingNote><Skeleton width="100%" height="1.4rem" /><Skeleton width="80%" height="1rem" /><Skeleton width="100%" height="1.4rem" /></> : <>
      <article aria-label={future ? 'Receitas previstas' : 'Receitas recebidas'}>
        <Row label={future ? 'Receitas previstas' : 'Receitas recebidas'} value={income} tone="income" main />
        {fromPj && <Row label="Repasses da PJ" value={fromPj} />}
        {own !== null && !isNegativeDecimal(own) && <Row label="Receitas próprias" value={own} />}
      </article>
      {notIncome && <article aria-label="Entradas que não são receita"><Row label="Outras entradas (resgates, crédito para Pix)" value={notIncome} /></article>}
      <article className="ov-movement__out" aria-label={future ? 'Consumo previsto' : 'Consumo realizado'}><Row label={future ? 'Consumo previsto' : 'Consumo realizado'} value={consumption} main /></article>
    </>}
  </section>
}

function Row({ label, value, tone, main = false }: { label: string; value: string | null; tone?: 'income'; main?: boolean }) {
  return <p className={`ov-movement__row${main ? ' ov-movement__row--main' : ''}`}><span>{label}</span><FinancialAmount as="strong" value={value} tone={tone} /></p>
}
