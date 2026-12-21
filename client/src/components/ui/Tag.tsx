import type { ReactNode } from 'react'

export type TagTone = 'neutral' | 'warning' | 'danger'

/**
 * Etiqueta (DESIGN-SYSTEM §4): um estado em texto. Neutra por padrão; cor só para atenção (warning) ou problema (danger) — item pago
 * numa lista de pagos não precisa de verde. O texto sempre diz o estado; a cor só reforça.
 */
export function Tag({ tone = 'neutral', title, className, children }: { tone?: TagTone; title?: string; className?: string; children: ReactNode }) {
  const classes = ['tag', tone !== 'neutral' && `tag--${tone}`, className].filter(Boolean).join(' ')
  return <span className={classes} title={title}>{children}</span>
}
