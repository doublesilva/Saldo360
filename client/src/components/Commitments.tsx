import type { ReactNode } from 'react'
import type { CommitmentSection } from '../routing'
import { Tabs, TabPanel, type Choice } from './ui/Tabs'

const tabs: readonly Choice<CommitmentSection>[] = [['planned', 'Previsões'], ['recurrences', 'Recorrências'], ['debts', 'Dívidas']]

/**
 * Compromissos (FINUX-57): Previsões, Recorrências e Dívidas são fontes do mesmo conjunto, o que já está assumido, e ficam numa página com três abas.
 * Cada aba continua sendo a sua tela (endereço próprio, título na barra superior e uma só ação principal); trocar de aba é trocar de endereço.
 */
export function Commitments({ section, onSelect, children }: { section: CommitmentSection; onSelect: (section: CommitmentSection) => void; children: ReactNode }) {
  return <div className="commitments">
    <Tabs label="Tipos de compromisso" idPrefix="commitments" items={tabs} value={section} onChange={onSelect} />
    <TabPanel idPrefix="commitments" value={section}>{children}</TabPanel>
  </div>
}
