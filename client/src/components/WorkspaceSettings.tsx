import { useEffect, useState } from 'react'
import type { ResetResult } from '../api/financialReset'
import { getIntegrationsAccess } from '../api/integrations'
import type { SettingsTabKey } from '../routing'
import { CompetenceInput } from './CompetenceInput'
import { Families } from './Families'
import { FinancialReset } from './FinancialReset'
import { FoodProvisionSettings } from './FoodProvisionSettings'
import { IncomeForecastEditor } from './IncomeForecastEditor'
import { IntegrationSettings } from './IntegrationSettings'
import { OperationalError, OperationalLoading } from './OperationalFeedback'
import { OverdraftTermsSettings } from './OverdraftTermsSettings'
import { SettingsLink } from './SettingsLink'
import { TelegramSummarySettings } from './TelegramSummarySettings'
import { Tabs, TabPanel, type Choice } from './ui/Tabs'
import { WorkingCalendarView } from './WorkingCalendarView'

const tabs: readonly Choice<SettingsTabKey>[] = [['calculation', 'Cálculo'], ['days', 'Dias úteis'], ['family', 'Família e avisos'], ['integrations', 'Integrações'], ['reset', 'Apagar dados']]
export type SettingsDestination = 'budgets' | 'categories' | 'automation'

/**
 * Configurações (FINUX-60): todo parâmetro que altera uma projeção é definido aqui, e as telas que o usam têm uma ligação para cá (SettingsLink). Metas continuam só no
 * Integrações só aparece para quem administra a instalação. Metas continuam só no
 * Orçamento (decisão D1) e Automação é uma tela própria do mesmo destino do menu: daqui há atalhos. Apagar os dados fica sozinho na última aba.
 */
export function WorkspaceSettings({ workspaceId, tab: requested, competence, onSelect, onNavigate, automation = false, onChanged, onReset }: {
  workspaceId: string; tab: SettingsTabKey; competence: string; onSelect: (tab: SettingsTabKey, competence: string) => void
  onNavigate: (target: SettingsDestination) => void; automation?: boolean; onChanged?: () => void; onReset: (result: ResetResult) => void
}) {
  const [familiesOpen, setFamiliesOpen] = useState(false)
  const [access, setAccess] = useState<boolean | { error: unknown } | null>(null)
  const [accessReload, setAccessReload] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    getIntegrationsAccess(controller.signal).then(value => { if (!controller.signal.aborted) setAccess(value) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setAccess({ error }) })
    return () => controller.abort()
  }, [accessReload])
  // O link direto espera a resposta; sem permissão, abre a primeira aba, como qualquer aba que não existe.
  const tab = requested === 'integrations' && access === false ? 'calculation' : requested
  const visibleTabs = tabs.filter(([key]) => key !== 'integrations' || access === true || tab === 'integrations')
  const month = <label className="settings-month">Mês<CompetenceInput value={competence} onChange={value => onSelect(tab, value)} /></label>
  return <div className="settings">
    <Tabs label="Seções das configurações" idPrefix="settings" items={visibleTabs} value={tab} onChange={next => onSelect(next, competence)} />
    <TabPanel idPrefix="settings" value={tab}>
      {tab === 'calculation' && <div className="settings-panel">
        <OverdraftTermsSettings workspaceId={workspaceId} onSaved={() => onChanged?.()} />
        <section className="card" aria-labelledby="settings-estimates-title">
          <h2 id="settings-estimates-title">Estimativas</h2>
          <p className="meta">Entram na projeção e no saldo previsto. O mês escolhido vale para os ajustes que são de um mês só.</p>
          {month}
          <FoodProvisionSettings workspaceId={workspaceId} competence={competence} onSaved={() => onChanged?.()} />
          <IncomeForecastEditor key={competence} workspaceId={workspaceId} from={competence} onChanged={() => onChanged?.()} />
        </section>
        <section className="card" aria-labelledby="settings-others-title">
          <h2 id="settings-others-title">Também entram no cálculo</h2>
          <ul className="settings-links">
            <li><SettingsLink tab="days" competence={competence}>Dias úteis</SettingsLink><span className="meta">Contagem usada na receita PJ por horas.</span></li>
            <li><button type="button" className="button--link" onClick={() => onNavigate('budgets')}>Metas do Orçamento</button><span className="meta">Limites usados no cenário até as metas.</span></li>
            <li><button type="button" className="button--link" onClick={() => onNavigate('categories')}>Categorias</button><span className="meta">Tipo de despesa e o que é essencial.</span></li>
            {automation && <li><button type="button" className="button--link" onClick={() => onNavigate('automation')}>Automação</button><span className="meta">Bancos conectados e categorização.</span></li>}
          </ul>
        </section>
      </div>}
      {tab === 'days' && <section className="card" aria-labelledby="settings-days-title"><h2 id="settings-days-title">Dias úteis</h2>{month}<WorkingCalendarView workspaceId={workspaceId} competence={competence} /></section>}
      {tab === 'family' && <div className="settings-panel">
        <h2 className="sr-only">Família e avisos</h2>
        <section className="card" aria-labelledby="optional-family-title"><h3 id="optional-family-title">Família opcional</h3><button type="button" aria-expanded={familiesOpen} aria-controls="optional-family-management" onClick={() => setFamiliesOpen(value => !value)}>Gerenciar famílias e integrantes</button>
          {familiesOpen && <div id="optional-family-management"><p className="notice">Vínculos familiares não compartilham seu orçamento pessoal.</p><Families /></div>}
        </section>
        <TelegramSummarySettings workspaceId={workspaceId} />
      </div>}
      {tab === 'integrations' && (access === true ? <IntegrationSettings /> : access === null || access === false ? <OperationalLoading>Conferindo o acesso…</OperationalLoading>
        : <OperationalError error={access.error} onRetry={() => { setAccess(null); setAccessReload(value => value + 1) }} />)}
      {tab === 'reset' && <FinancialReset workspaceId={workspaceId} onReset={onReset} />}
    </TabPanel>
  </div>
}
