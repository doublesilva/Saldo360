import { outlookPremises, type ReadyOutlook } from './outlookText'

/** As premissas da previsão de saída, a um toque, onde quer que a data apareça. */
export function OutlookPremises({ outlook }: { outlook: ReadyOutlook }) {
  return <details className="ov-details ov-outlook__premises"><summary>Como estimamos a saída</summary>
    <ul className="ov-note-list">{outlookPremises(outlook).map(premise => <li key={premise}>{premise}</li>)}</ul>
  </details>
}
