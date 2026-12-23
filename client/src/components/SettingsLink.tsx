import { createContext, useContext, type ReactNode } from 'react'
import type { SettingsTabKey } from '../routing'

/** Abre Configurações na aba pedida. Fica num contexto porque telas distantes entre si usam os mesmos parâmetros de cálculo (FINUX-60). */
export const SettingsNavigation = createContext<((tab: SettingsTabKey, competence?: string) => void) | null>(null)

/** Ligação de quem usa um parâmetro para o lugar onde ele é definido. Fora do site (testes de uma tela só), é apenas texto. */
export function SettingsLink({ tab = 'calculation', competence, children }: { tab?: SettingsTabKey; competence?: string; children: ReactNode }) {
  const open = useContext(SettingsNavigation)
  return open ? <button type="button" className="button--link" onClick={() => open(tab, competence)}>{children}</button> : <>{children}</>
}
