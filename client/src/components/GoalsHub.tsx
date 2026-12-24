import type { ComponentProps } from 'react'
import type { GoalsTabKey } from '../routing'
import { FinancialGoals } from './FinancialGoals'
import { NetWorth } from './goals/NetWorth'
import { Tabs, TabPanel, type Choice } from './ui/Tabs'

const tabs: readonly Choice<GoalsTabKey>[] = [['goals', 'Objetivos'], ['netWorth', 'Patrimônio']]

/** Objetivos (quanto guardar para um alvo) e Patrimônio (o que se tem menos o que se deve): os dois respondem se a pessoa está avançando no longo prazo (FINUX-66). */
export function GoalsHub({ tab, onSelectTab, onRegisterDebt, ...goals }: ComponentProps<typeof FinancialGoals> & { tab: GoalsTabKey; onSelectTab: (tab: GoalsTabKey) => void; onRegisterDebt: () => void }) {
  return <div className="goals-hub">
    <Tabs label="Seções de Objetivos" idPrefix="goals" items={tabs} value={tab} onChange={onSelectTab} />
    <TabPanel idPrefix="goals" value={tab}>
      {tab === 'goals' ? <FinancialGoals key={goals.initialGoalId} {...goals} /> : <NetWorth workspaceId={goals.workspaceId} refreshKey={goals.refreshKey} onRegisterDebt={onRegisterDebt} onChooseCategories={goals.onChooseEssentials} />}
    </TabPanel>
  </div>
}
