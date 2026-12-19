import { outlookPremises, type ReadyOutlook } from './outlookText'

/** As premissas da previsão de saída, a um toque, onde quer que a data apareça. */
export function OutlookPremises({ outlook, label = 'Como estimamos a saída' }: { outlook: ReadyOutlook; label?: string }) {
  return <details className="ov-details ov-outlook__premises"><summary>{label}</summary>
    <ul className="ov-note-list">{outlookPremises(outlook).map(premise => <li key={premise}>{premise}</li>)}</ul>
  </details>
}
