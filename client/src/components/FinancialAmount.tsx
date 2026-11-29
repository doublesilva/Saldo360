import { formatBrlDecimal, isZeroDecimal } from '../money'

export function FinancialAmount({ value, className, tone, as: Element = 'p' }: { value: string | null; className?: string; tone?: 'income'; as?: 'p' | 'span' | 'strong' | 'dd' }) {
  const state = value === null ? undefined : value.startsWith('-') && !isZeroDecimal(value) ? 'negative' : tone
  return <Element className={className ? `financial-amount ${className}` : 'financial-amount'} data-tone={state} data-unavailable={value === null || undefined}>
    {value === null ? 'Indisponível' : formatBrlDecimal(value)}
  </Element>
}
