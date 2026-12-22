import type { Go } from './Overview'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import { Icon } from '../Icon'
import { severityText, VISIBLE_ITEMS, visibleItems, type PriorityAction, type PriorityItem } from './priorityItems'

// Próximas ações: até duas decisões em linhas compactas que levam direto a onde resolver. As evidências e os demais avisos ficam no sino do cabeçalho, na mesma ordem.
// A gravidade vem no ícone e em texto (para leitores de tela), além da cor. Cada fonte carrega e falha de forma independente: o que já está confirmado aparece enquanto o resto carrega.

export interface AlertsState { loading: boolean; failed: boolean }

const runner = (onNavigate: Go, onReload: () => void) => (action: PriorityAction) => { if (action.reload) onReload(); else if (action.to) onNavigate(action.to.section, action.to.context) }

/** Lista completa de avisos, com evidências e ações (sino). */
export function AlertList({ id, items, onNavigate, onReload }: { id?: string; items: PriorityItem[]; onNavigate: Go; onReload: () => void }) {
  const run = runner(onNavigate, onReload)
  return <ul id={id} className="ov-alerts__list">{items.map(item => <li key={item.key} className={`ov-alert ov-alert--${item.rank}`}>
    <p className="ov-alert__head"><span className="ov-alert__severity">{severityText[item.rank]}</span> <strong>{item.title}</strong></p>
    <p className="ov-alert__evidence">{item.impact}</p>
    {item.action && <button type="button" className={item.rank === 1 ? 'button--primary' : 'ov-link'} onClick={() => run(item.action as PriorityAction)}>{item.action.label}{item.rank === 1 ? '' : ' ›'}</button>}
    {item.causes && item.causes.length > 1 && <details className="ov-details">
      <summary>Evidências e alternativas</summary>
      <ul>{item.causes.map(cause => <li key={cause.key}>
        <p className="ov-meta">{cause.text}</p>
        {cause.action && cause.action !== item.action && <button type="button" className="ov-link" onClick={() => { if (cause.action) run(cause.action) }}>{cause.action.label} ›</button>}
      </li>)}</ul>
    </details>}
  </li>)}</ul>
}

/**
 * `covered`: avisos já respondidos por outro bloco da página (situação do mês, recuperação do cheque especial, orçamento); continuam no sino, mas não se repetem aqui.
 * Enquanto carrega, o bloco já ocupa o lugar das duas ações: as respostas chegam em momentos diferentes e empurravam o que está abaixo.
 */
export function OverviewAlerts({ items, covered = [], state, onNavigate, onReload, onOpenAll }: { items: PriorityItem[]; covered?: readonly string[]; state: AlertsState; onNavigate: Go; onReload: () => void; onOpenAll: () => void }) {
  const shown = visibleItems(items.filter(item => !covered.includes(item.key)), false)
  const run = runner(onNavigate, onReload)
  const hidden = items.length - shown.length
  return <section className="ov-card ov-alerts" aria-labelledby="ov-alerts-title" aria-busy={state.loading || undefined}>
    <h3 id="ov-alerts-title" className="ov-card__title"><Icon name="bell" />Próximas ações</h3>
    {shown.length > 0 && <ul id="ov-alerts-list" className="ov-actions">{shown.map(item => <li key={item.key} className={`ov-action ov-action--${item.rank}`}>
      {item.action ? <button type="button" onClick={() => run(item.action as PriorityAction)}><ActionText item={item} /><span className="visually-hidden">{item.action.label}</span><span className="ov-action__go" aria-hidden="true">›</span></button>
        : <div><ActionText item={item} /></div>}
    </li>)}</ul>}
    {state.loading && <div className="ov-alerts__loading">
      <LoadingNote>{items.length === 0 ? 'Verificando pontos de atenção' : 'Carregando mais sinais'}</LoadingNote>
      {Array.from({ length: VISIBLE_ITEMS - shown.length }, (_, row) => <div key={row} className="ov-alerts__placeholder"><Skeleton width="90%" height="1rem" /><Skeleton width="60%" height=".8rem" /></div>)}
      {hidden <= 0 && <div className="ov-alerts__placeholder-more" />}
    </div>}
    {state.failed && !state.loading && <p className="ov-meta ov-alerts__failed" role="alert">Não foi possível carregar todos os sinais, então esta lista pode estar incompleta. <button type="button" className="ov-link" onClick={onReload}>Tentar novamente</button></p>}
    {!state.loading && !state.failed && shown.length === 0 && <p className="ov-empty ov-alerts__empty">{items.length === 0 ? 'Nenhuma ação prioritária identificada com os dados atuais.' : 'Nenhuma outra ação além do que esta página já mostra.'}</p>}
    {hidden > 0 && <button type="button" className="ov-link ov-alerts__more" aria-haspopup="dialog" onClick={onOpenAll}>{items.length === 1 ? 'Ver o aviso no sino' : `Ver todas as ${items.length} ações no sino`}</button>}
  </section>
}

function ActionText({ item }: { item: PriorityItem }) {
  return <>
    <Icon name={item.rank === 1 ? 'alert' : 'notice'} />
    <span className="ov-action__text"><span className="visually-hidden">{severityText[item.rank]}: </span><strong>{item.title}</strong> <small>{item.impact}</small></span>
  </>
}
