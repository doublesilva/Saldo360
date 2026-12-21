import { useId } from 'react'
import type { Choice } from './Tabs'

/**
 * Alternador (DESIGN-SYSTEM §4): muda a forma de ver o mesmo conteúdo, com até três opções. Usa botões de opção nativos, então as setas
 * trocam a escolha e o leitor de tela anuncia "1 de 3". Nenhuma opção fica marcada quando o valor atual não está entre elas.
 */
export function Segmented<T extends string>({ label, options, value, onChange, className }: {
  label: string; options: readonly Choice<T>[]; value: T | null; onChange: (value: T) => void; className?: string
}) {
  const name = useId()
  return <div className={className ? `segmented ${className}` : 'segmented'} role="radiogroup" aria-label={label}>
    {options.map(([id, text]) => <label key={id} className="segmented__option">
      <input type="radio" name={name} value={id} checked={id === value} onChange={() => onChange(id)} /><span>{text}</span>
    </label>)}
  </div>
}
