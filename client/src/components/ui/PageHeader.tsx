import type { ReactNode } from 'react'

/**
 * Faixa de contexto da página (design system, seção 3): o título fica só na barra superior, então aqui vão o mês e o escopo que valem para a página inteira e,
 * à direita, a única ação principal. Ações secundárias aparecem como link ao lado dela.
 */
export function PageHeader({ label, context, primary, secondary }: { label: string; context?: ReactNode; primary?: ReactNode; secondary?: ReactNode }) {
  return <div className="page-header" role="group" aria-label={label}>
    {context && <div className="page-header__context">{context}</div>}
    {(primary || secondary) && <div className="page-header__actions">{secondary}{primary}</div>}
  </div>
}
