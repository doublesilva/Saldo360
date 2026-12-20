import { useId, useRef, useState } from 'react'
import { addCalendarMonths, formatMonthYear, todayInSaoPaulo } from '../../dates'

const shift = (month: string, offset: number) => addCalendarMonths(`${month}-01`, offset).slice(0, 7)

/**
 * Seletor de mês do design system: ‹ dezembro de 2026 ›. Tocar no nome abre a escolha do mês; Esc fecha e devolve o foco ao nome. "Mês atual" só aparece fora
 * do mês atual. `value` e `onChange` usam AAAA-MM; a tela nunca mostra esse formato.
 */
export function MonthNavigator({ value, onChange, current = todayInSaoPaulo().slice(0, 7) }: { value: string; onChange: (month: string) => void; current?: string }) {
  const [choosing, setChoosing] = useState(false)
  const name = useRef<HTMLButtonElement>(null)
  const inputId = useId()
  const close = () => { setChoosing(false); requestAnimationFrame(() => name.current?.focus()) }
  return <div className="month-navigator" role="group" aria-label="Mês">
    <button type="button" className="month-navigator__step" aria-label="Mês anterior" onClick={() => onChange(shift(value, -1))}>‹</button>
    {choosing
      ? <span className="month-navigator__choice"><label className="visually-hidden" htmlFor={inputId}>Escolher mês</label>
        <input id={inputId} type="month" autoFocus defaultValue={value}
          onKeyDown={event => { if (event.key === 'Escape') { event.preventDefault(); close() } }}
          onChange={event => { if (/^\d{4}-\d{2}$/.test(event.target.value)) { onChange(event.target.value); close() } }}
          onBlur={() => setChoosing(false)} /></span>
      : <button ref={name} type="button" className="month-navigator__name" aria-label={`${formatMonthYear(`${value}-01`)}, escolher outro mês`} onClick={() => setChoosing(true)}>
        {formatMonthYear(`${value}-01`)}</button>}
    <button type="button" className="month-navigator__step" aria-label="Próximo mês" onClick={() => onChange(shift(value, 1))}>›</button>
    {value !== current && <button type="button" className="button--link month-navigator__today" onClick={() => onChange(current)}>Mês atual</button>}
  </div>
}
