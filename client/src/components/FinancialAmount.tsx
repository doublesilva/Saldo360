import { formatBrlDecimal, isZeroDecimal } from '../money'
import { valuesHidden } from '../privacy'

export function FinancialAmount({ value, className, tone, signed = false, as: Element = 'p' }: { value: string | null; className?: string; tone?: 'income'; /** Mostra "+" nos valores positivos (resultado, variação). */ signed?: boolean; as?: 'p' | 'span' | 'strong' | 'dd' }) {
  const state = value === null ? undefined : value.startsWith('-') && !isZeroDecimal(value) ? 'negative' : tone
  return <Element className={className ? `financial-amount ${className}` : 'financial-amount'} data-tone={state} data-unavailable={value === null || undefined}>
    {value === null ? 'Indisponível' : `${signed && !valuesHidden() && state !== 'negative' && !isZeroDecimal(value) ? '+' : ''}${formatBrlDecimal(value)}`}
  </Element>
}
