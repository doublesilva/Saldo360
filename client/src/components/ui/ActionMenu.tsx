import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react'

const menuItems = (root: HTMLElement | null) => [...(root?.querySelectorAll<HTMLButtonElement>('[role="menuitem"]:not(:disabled)') ?? [])]

export interface Action { label: string; onSelect: () => void; disabled?: boolean; destructive?: boolean }

/**
 * Menu "Mais ações": guarda as ações raras ou destrutivas de um item, para que só a mais comum fique à vista. Abre com o botão (Enter, Espaço ou seta para
 * baixo), percorre com as setas, Home e End, e fecha com Esc, Tab, um clique fora ou ao escolher; o foco volta ao botão. Sem ações, não aparece.
 */
export function ActionMenu({ label, actions }: { label: string; actions: Action[] }) {
  const [open, setOpen] = useState(false)
  const id = useId()
  const root = useRef<HTMLDivElement>(null)
  const trigger = useRef<HTMLButtonElement>(null)

  useEffect(() => {
    if (!open) return
    menuItems(root.current)[0]?.focus()
    const outside = (event: PointerEvent) => { if (!root.current?.contains(event.target as Node)) setOpen(false) }
    document.addEventListener('pointerdown', outside)
    return () => document.removeEventListener('pointerdown', outside)
  }, [open])

  if (actions.length === 0) return null
  const close = () => { setOpen(false); trigger.current?.focus() }
  const onMenuKey = (event: KeyboardEvent) => {
    const list = menuItems(root.current); const at = list.indexOf(document.activeElement as HTMLButtonElement)
    const go = (index: number) => { event.preventDefault(); list[(index + list.length) % list.length]?.focus() }
    if (event.key === 'ArrowDown') go(at + 1)
    else if (event.key === 'ArrowUp') go(at - 1)
    else if (event.key === 'Home') go(0)
    else if (event.key === 'End') go(list.length - 1)
    else if (event.key === 'Escape') { event.preventDefault(); close() }
    else if (event.key === 'Tab') setOpen(false)
  }
  return <div className="action-menu" ref={root}>
    <button ref={trigger} type="button" className="action-menu__trigger" aria-haspopup="menu" aria-expanded={open} aria-controls={open ? `${id}-menu` : undefined} aria-label={`Mais ações: ${label}`}
      onClick={() => setOpen(value => !value)} onKeyDown={event => { if (event.key === 'ArrowDown' && !open) { event.preventDefault(); setOpen(true) } }}>
      Mais ações <span aria-hidden="true">▾</span>
    </button>
    {open && <div className="action-menu__list" role="menu" id={`${id}-menu`} aria-label={`Ações de ${label}`} onKeyDown={onMenuKey}>
      {actions.map(action => <button key={action.label} type="button" role="menuitem" tabIndex={-1} disabled={action.disabled}
        className={action.destructive ? 'action-menu__item action-menu__item--danger' : 'action-menu__item'} onClick={() => { close(); action.onSelect() }}>{action.label}</button>)}
    </div>}
  </div>
}
