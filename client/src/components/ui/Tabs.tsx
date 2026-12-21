import { useEffect, useRef, type KeyboardEvent, type ReactNode } from 'react'

export type Choice<T extends string> = readonly [id: T, label: string]

const tabId = (prefix: string, id: string) => `${prefix}-tab-${id}`

/** Painel ligado às abas. Fica separado de Tabs porque algumas telas põem filtros entre as abas e o conteúdo. */
export function TabPanel({ idPrefix, value, children }: { idPrefix: string; value: string; children: ReactNode }) {
  return <div id={`${idPrefix}-panel`} role="tabpanel" aria-labelledby={tabId(idPrefix, value)} tabIndex={0}>{children}</div>
}

/**
 * Abas (DESIGN-SYSTEM §4): trocam o conteúdo da página. Até cinco, numa linha só; no celular deslizam. Só a aba escolhida entra na
 * ordem do Tab; as setas, Home e End trocam de aba (ativação automática, padrão WAI-ARIA).
 */
export function Tabs<T extends string>({ label, idPrefix, items, value, onChange }: {
  label: string; idPrefix: string; items: readonly Choice<T>[]; value: T; onChange: (value: T) => void
}) {
  const list = useRef<HTMLDivElement>(null)
  // No celular a faixa desliza: a aba escolhida (inclusive a que veio do endereço) fica à vista, sem mexer na rolagem da página.
  useEffect(() => {
    const box = list.current; const tab = box?.querySelector<HTMLElement>('[aria-selected="true"]')
    if (!box || !tab || (tab.offsetLeft >= box.scrollLeft && tab.offsetLeft + tab.offsetWidth <= box.scrollLeft + box.clientWidth)) return
    box.scrollLeft = tab.offsetLeft - (box.clientWidth - tab.offsetWidth) / 2
  }, [value])
  const onKeyDown = (event: KeyboardEvent) => {
    const count = items.length; const index = items.findIndex(([id]) => id === value)
    const next = event.key === 'ArrowRight' ? (index + 1) % count : event.key === 'ArrowLeft' ? (index - 1 + count) % count
      : event.key === 'Home' ? 0 : event.key === 'End' ? count - 1 : -1
    if (next < 0) return
    event.preventDefault()
    onChange(items[next][0])
    list.current?.querySelectorAll<HTMLButtonElement>('[role="tab"]')[next]?.focus()
  }
  return <div ref={list} className="tabs" role="tablist" aria-label={label} onKeyDown={onKeyDown}>
    {items.map(([id, text]) => <button key={id} type="button" role="tab" className="tabs__tab" id={tabId(idPrefix, id)} aria-selected={id === value}
      aria-controls={`${idPrefix}-panel`} tabIndex={id === value ? 0 : -1} onClick={() => onChange(id)}>{text}</button>)}
  </div>
}
