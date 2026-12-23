import { createContext, useContext, useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import type { PlanActualScopeChoice } from '../../api/planActual'
import { Icon } from '../Icon'
import { OverviewCompositionItems } from './OverviewCompositionItems'

/** Recorte da tela (mês e conta), o mesmo de todos os indicadores. */
export interface IndicatorScope { workspaceId: string; competence: string; scope: PlanActualScopeChoice; consolidated: boolean }
const ScopeContext = createContext<IndicatorScope | null>(null)
export const IndicatorItemsScope = ({ children, ...scope }: IndicatorScope & { children: ReactNode }) => <ScopeContext.Provider value={scope}>{children}</ScopeContext.Provider>

/**
 * FINUX-17: "Ver itens" ao lado de um indicador de decisão. Abre, numa janela, o que forma o número (valor, data e origem), com a soma conferida pelo servidor; só busca ao abrir.
 * `label` nomeia o indicador; `intro` diz como ler a lista quando a soma não é o próprio número mostrado ou parte de um saldo. `competence` abre outro mês (o padrão é o da tela) e `text` troca o
 * texto do botão.
 */
export function IndicatorItems({ code, label, intro, competence, text = 'Ver itens' }: { code: string; label: string; intro?: string; competence?: string; text?: string }) {
  const scope = useContext(ScopeContext)
  const [open, setOpen] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  if (!scope) return null
  const close = () => { setOpen(false); trigger.current?.focus() }
  return <>
    <button ref={trigger} type="button" className="ov-link ov-items-link" aria-haspopup="dialog" aria-label={`Ver itens de ${label.toLowerCase()}`} onClick={() => setOpen(true)}>{text} ›</button>
    {open && <ItemsDialog scope={competence ? { ...scope, competence } : scope} code={code} label={label} intro={intro} onClose={close} />}
  </>
}

function ItemsDialog({ scope, code, label, intro, onClose }: { scope: IndicatorScope; code: string; label: string; intro?: string; onClose: () => void }) {
  const panel = useRef<HTMLDivElement>(null)
  const title = useId()
  useEffect(() => { panel.current?.focus() }, [])
  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape') { event.stopPropagation(); onClose() }
    if (event.key !== 'Tab') return
    // O foco fica na janela enquanto ela está aberta.
    const focusable = [...panel.current?.querySelectorAll<HTMLElement>('button, a[href], [tabindex="0"]') ?? []]
    const first = focusable[0]; const last = focusable.at(-1)
    if (event.shiftKey && (document.activeElement === first || document.activeElement === panel.current)) { event.preventDefault(); last?.focus() }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first?.focus() }
  }
  // Fora do bloco do indicador: ele é um contêiner de layout e prenderia a janela dentro de si.
  return createPortal(<div className="ov ov-dialog" onClick={event => { if (event.target === event.currentTarget) onClose() }}>
    <div ref={panel} className="ov-dialog__panel" role="dialog" aria-modal="true" aria-labelledby={title} tabIndex={-1} onKeyDown={onKeyDown}>
      <header className="ov-dialog__head"><h3 id={title}>{label}</h3>
        <button type="button" className="ov-icon-button" aria-label="Fechar" onClick={onClose}><Icon name="close" /></button></header>
      <div className="ov-dialog__body" tabIndex={0} role="group" aria-label="Itens">
      {intro && <p className="ov-meta">{intro}</p>}
      <OverviewCompositionItems id={`${title}-items`} workspaceId={scope.workspaceId} competence={scope.competence} scope={scope.scope} code={code} label={label} consolidated={scope.consolidated} noun="indicador" />
      </div>
    </div>
  </div>, document.body)
}
