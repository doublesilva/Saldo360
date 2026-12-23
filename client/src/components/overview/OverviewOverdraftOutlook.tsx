import { SettingsLink } from '../SettingsLink'
import { Icon } from '../Icon'
import { OutlookPremises } from './OutlookPremises'
import { exitHeadline, type ReadyOutlook } from './outlookText'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { money, shortMonth } from './overviewText'
import type { OutlookLoad } from './useOverdraftOutlook'

/** Recuperação financeira: quando a conta sai do cheque especial, em faixa (só com o já conhecido e gastando até as metas), e o maior uso até lá. Sem uso previsto, o bloco não existe. */
export function OverviewOverdraftOutlook({ load, onOpen, onPlan }: { load: OutlookLoad; onOpen: () => void; onPlan: () => void }) {
  if (load.state === 'none') return null
  return <section className="ov-card ov-outlook" aria-labelledby="ov-outlook-title" aria-busy={load.state === 'loading' || undefined}>
    <header className="ov-card__head"><h3 id="ov-outlook-title" className="ov-card__title"><Icon name="calendar" />Recuperação financeira</h3></header>
    {load.state === 'loading' ? <><LoadingNote>Carregando a recuperação</LoadingNote><Skeleton width="min(12rem, 80%)" height="2rem" /><Skeleton width="60%" height=".8rem" /></>
      : <Outlook outlook={load.outlook} onOpen={onOpen} onPlan={onPlan} />}
  </section>
}

function Outlook({ outlook, onOpen, onPlan }: { outlook: ReadyOutlook; onOpen: () => void; onPlan: () => void }) {
  const { title, detail, hasExit } = exitHeadline(outlook)
  const { known, targets, charges, chargesIncluded, horizonMonths } = outlook
  return <>
    <div className="ov-outlook__main">
      <p className={`ov-outlook__month ${hasExit ? 'ov-positive' : 'ov-negative'}`}>{title}</p>
      <p className="ov-meta">{detail}</p>
    </div>
    <div className="ov-outlook__peak">
      <p className="ov-meta">Maior uso previsto</p>
      <p className="ov-outlook__peak-value">{money(known.deepestUsed)} · {shortMonth(known.deepestMonth)}</p>
      {targets && targets.deepestUsed !== known.deepestUsed && <p className="ov-meta">Até {money(targets.deepestUsed)} gastando até as metas</p>}
      {charges !== null && <><p className="ov-meta ov-outlook__charges">Juros e IOF estimados {known.exitMonth ? `até ${shortMonth(known.exitMonth)}` : `em ${horizonMonths} meses`}</p>
        <p className="ov-outlook__peak-value">{money(charges)}</p></>}
      {!chargesIncluded && <p className="ov-meta">Sem juros e IOF do cheque especial. <SettingsLink>Informar a taxa</SettingsLink></p>}
    </div>
    <OutlookPremises outlook={outlook} />
    <button type="button" className="ov-link ov-link--action" onClick={onOpen}>Ver recuperação ›</button>
    <button type="button" className="ov-link ov-link--action" onClick={onPlan}>Planejar a saída ›</button>
  </>
}
