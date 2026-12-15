import { useEffect, useRef } from 'react'
import type { Go } from './Overview'
import { Icon } from '../Icon'
import { AlertList, type AlertsState } from './OverviewAlerts'
import type { PriorityItem } from './priorityItems'

/**
 * Sino de avisos (F7): a lista completa de pontos de atenção, na mesma ordem da página, sem ocupar o corpo da tela. O número diz quantos são; os de prioridade alta
 * aparecem destacados no próprio botão. Abre por clique, fecha por Esc, pelo botão Fechar ou ao escolher uma ação.
 */
export function OverviewBell({ items, state, open, onOpenChange, onNavigate, onReload }: {
  items: PriorityItem[]; state: AlertsState; open: boolean; onOpenChange: (open: boolean) => void; onNavigate: Go; onReload: () => void
}) {
  const panel = useRef<HTMLElement>(null)
  const urgent = items.filter(item => item.rank === 1).length
  useEffect(() => {
    if (!open) return
    panel.current?.focus()
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') onOpenChange(false) }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [open, onOpenChange])
  const label = state.loading && items.length === 0 ? 'Avisos (carregando)' : `Avisos: ${items.length}${urgent > 0 ? `, ${urgent} de prioridade alta` : ''}`
  const go: Go = (section, context) => { onOpenChange(false); onNavigate(section, context) }
  return <div className="ov-bell">
    <button type="button" className={`ov-icon-button ov-bell__button${urgent > 0 ? ' ov-bell__button--urgent' : ''}`} aria-label={label} aria-haspopup="dialog" aria-expanded={open}
      aria-controls="ov-bell-panel" onClick={() => onOpenChange(!open)}>
      <Icon name="bell" />{items.length > 0 && <span className="ov-bell__count" aria-hidden="true">{items.length}</span>}
    </button>
    {open && <section id="ov-bell-panel" ref={panel} tabIndex={-1} className="ov-bell__panel" role="dialog" aria-labelledby="ov-bell-title">
      <header className="ov-bell__head">
        <h3 id="ov-bell-title">Todos os avisos</h3>
        <button type="button" className="ov-link" onClick={() => onOpenChange(false)}>Fechar</button>
      </header>
      {items.length > 0 ? <AlertList items={items} onNavigate={go} onReload={onReload} />
        : <p className="ov-empty">{state.loading ? 'Verificando pontos de atenção…' : 'Nenhuma ação prioritária identificada com os dados atuais.'}</p>}
      {state.failed && !state.loading && <p className="ov-meta" role="alert">Não foi possível carregar todos os sinais, então esta lista pode estar incompleta.</p>}
    </section>}
  </div>
}
