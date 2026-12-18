import { Icon } from '../Icon'
import { OVERDRAFT_OUTLOOK_MONTHS } from './overdraftOutlook'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { money, monthTitle, shortMonth } from './overviewText'
import type { OutlookLoad } from './useOverdraftOutlook'

/** Recuperação financeira: quando a conta sai do cheque especial (primeiro mês positivo o mês inteiro) e o maior uso previsto até lá. Sem uso previsto, o bloco não existe. */
export function OverviewOverdraftOutlook({ load, onOpen }: { load: OutlookLoad; onOpen: () => void }) {
  if (load.state === 'none') return null
  return <section className="ov-card ov-outlook" aria-labelledby="ov-outlook-title" aria-busy={load.state === 'loading' || undefined}>
    <header className="ov-card__head"><h3 id="ov-outlook-title" className="ov-card__title"><Icon name="calendar" />Recuperação financeira</h3></header>
    {load.state === 'loading' ? <><LoadingNote>Carregando a recuperação</LoadingNote><Skeleton width="min(12rem, 80%)" height="2rem" /><Skeleton width="60%" height=".8rem" /></> : <>
      <div className="ov-outlook__main">
        {load.outlook.exit
          ? <><p className="ov-outlook__month ov-positive">{monthTitle(load.outlook.exit.month)}</p><p className="ov-meta">Saída prevista do cheque especial</p></>
          : <><p className="ov-outlook__month ov-negative">Sem saída prevista</p><p className="ov-meta">A conta segue no cheque especial nos próximos {OVERDRAFT_OUTLOOK_MONTHS} meses</p></>}
      </div>
      <div className="ov-outlook__peak">
        <p className="ov-meta">Maior uso previsto</p>
        <p className="ov-outlook__peak-value">{money(load.outlook.deepest.minimumProjectedBalance.replace('-', ''))} · {shortMonth(load.outlook.deepest.month)}</p>
        {load.outlook.charges !== null && <><p className="ov-meta ov-outlook__charges">Juros e IOF estimados {load.outlook.exit ? 'até a saída' : `em ${OVERDRAFT_OUTLOOK_MONTHS} meses`}</p>
          <p className="ov-outlook__peak-value">{money(load.outlook.charges)}</p></>}
        {!load.chargesIncluded && <p className="ov-meta">Sem juros e IOF do cheque especial</p>}
      </div>
      <button type="button" className="ov-link ov-link--action" onClick={onOpen}>Ver recuperação ›</button>
    </>}
  </section>
}
