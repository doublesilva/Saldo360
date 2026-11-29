import type { ReactNode } from 'react'
import { FinancialAmount } from './FinancialAmount'
import { FinancialKind, type FinancialKindName } from './FinancialKind'

/**
 * FINUX-30 — cartão de indicador: rótulo, natureza em texto, valor em BRL com centavos e nota de origem.
 * `value === null` é "Indisponível" (nunca R$ 0,00); `partial` acrescenta o aviso de cobertura parcial.
 */
export function FinancialMetric({ label, value, kind, tone, partial, note, className }: {
  label: string; value: string | null; kind?: FinancialKindName; tone?: 'income'; partial?: boolean; note?: ReactNode; className?: string
}) {
  return <article className={className ? `financial-metric ${className}` : 'financial-metric'} data-partial={partial || undefined}>
    <h3 className="financial-metric__label">{label}</h3>
    {kind && <FinancialKind kind={kind} />}
    <FinancialAmount className="financial-metric__value" value={value} tone={tone} />
    {partial && <p className="financial-metric__partial" role="note">Dado parcial</p>}
    {note && <p className="financial-metric__note">{note}</p>}
  </article>
}
