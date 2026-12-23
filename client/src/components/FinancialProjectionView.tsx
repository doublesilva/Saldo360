import { useEffect, useMemo, useState } from 'react'
import { getFinancialProjection, PROJECTION_HORIZONS, type FinancialProjection, type ProjectionHorizon, type ProjectionScenarioName } from '../api/projection'
import { formatMonthYear } from '../dates'
import { CompetenceInput } from './CompetenceInput'
import { FoodProvisionSettings } from './FoodProvisionSettings'
import { IncomeForecastEditor } from './IncomeForecastEditor'
import { OperationalError, OperationalLoading } from './OperationalFeedback'
import { BalanceChart } from './ProjectionCharts'
import { ProjectionMonths } from './ProjectionPanels'
import { Segmented } from './ui/Segmented'
import { generalNotes, groupQuality, scenarioHints, scenarioLabels } from './projectionText'

type Load = { key: string; state: 'loading' } | { key: string; state: 'error'; error: unknown } | { key: string; state: 'loaded'; data: FinancialProjection }

/**
 * Projeção financeira: um gráfico e uma tabela do saldo PF ao fim de cada mês, um cenário por vez (FINUX-58). Os cenários são automáticos (só o já conhecido ou gastando
 * até as metas), não os "Cenários" configuráveis. Consome `monthly-plan/projection`; o navegador só apresenta os valores e nunca grava nada ao consultar.
 */
export function FinancialProjectionView({ workspaceId, from, onFrom, refreshKey }: { workspaceId: string; from: string; onFrom: (competence: string) => void; refreshKey: number }) {
  const [horizon, setHorizon] = useState<ProjectionHorizon>(6)
  const [name, setName] = useState<ProjectionScenarioName>('Current')
  const [picked, setPicked] = useState<string | null>(null)
  const [reload, setReload] = useState(0)
  const key = `${workspaceId}|${from}|${horizon}|${refreshKey}|${reload}`
  const [loaded, setLoaded] = useState<Load>({ key, state: 'loading' })
  const visible: Load = loaded.key === key ? loaded : { key, state: 'loading' }
  useEffect(() => {
    const controller = new AbortController()
    getFinancialProjection(workspaceId, from, horizon, controller.signal)
      .then(data => { if (!controller.signal.aborted) setLoaded({ key, state: 'loaded', data }) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setLoaded({ key, state: 'error', error }) })
    return () => controller.abort()
  }, [workspaceId, from, horizon, key])

  const data = visible.state === 'loaded' ? visible.data : null
  // Mantém a última projeção carregada na tela durante a recarga, para os filtros não piscarem vazios.
  const [last, setLast] = useState<FinancialProjection | null>(null)
  useEffect(() => { if (data) setLast(data) }, [data])
  const shown = data ?? last
  const scenario = shown?.scenarios.find(item => item.name === name)
  const selected = picked && scenario?.months.some(month => month.competence === picked) ? picked : null
  const groups = useMemo(() => groupQuality(scenario ? [scenario] : []), [scenario])
  const notes = useMemo(() => generalNotes(shown?.notes ?? [], groups), [shown, groups])
  const partial = [...groups, ...notes].some(group => group.message.severity === 'partial')

  return <div className="monthly-plan proj">
    <div className="proj-filters" role="group" aria-label="Filtros da projeção">
      <label>A partir de<CompetenceInput value={from} onChange={onFrom} label="Competência inicial" /></label>
      <label>Horizonte
        <select aria-label="Horizonte" value={horizon} onChange={event => setHorizon(Number(event.target.value) as ProjectionHorizon)}>
          {PROJECTION_HORIZONS.map(value => <option key={value} value={value}>{value} meses</option>)}
        </select></label>
      <Segmented label="Cenário" options={[['Current', scenarioLabels.Current], ['Ceilings', scenarioLabels.Ceilings]]} value={name} onChange={setName} />
    </div>

    {!shown && visible.state === 'loading' && <OperationalLoading>Carregando a projeção financeira…</OperationalLoading>}
    {visible.state === 'error' && <OperationalError error={visible.error} onRetry={() => setReload(value => value + 1)} />}

    {shown && scenario && <div className={visible.state === 'loading' ? 'ov-stale proj-body' : 'proj-body'} aria-busy={visible.state === 'loading' || undefined}>
      <p className="meta">{scenarioHints[name]}</p>
      {partial && <p className="notice notice--warning" role="note">Projeção parcial: os valores mostram só o que o sistema conhece. Veja os avisos no fim da página.</p>}
      <BalanceChart scenario={scenario} selected={selected} onSelect={setPicked} />
      <ProjectionMonths months={scenario.months} selected={selected} onSelect={setPicked} />
      <p className="meta">Posição em {shown.referenceDate.split('-').reverse().join('/')}. Só leitura: nada é gravado nem executado.{shown.monthCount < horizon ? ` A projeção alcança 36 meses a partir do mês corrente: aqui são ${shown.monthCount}.` : ''}</p>

      {groups.length + notes.length === 0 ? <p className="meta">Nenhum aviso: a cobertura é completa para o período consultado.</p>
        : <details className="proj-block proj-quality"><summary>Avisos sobre os dados ({groups.length + notes.length})</summary>
          <ul className="plan-card__notes">
            {[...groups, ...notes].map(group => <li key={group.code} data-severity={group.message.severity}>
              <strong>{group.message.severity === 'partial' ? 'Projeção parcial · ' : 'Informação · '}</strong>{group.message.text}
              {group.competences.length > 0 && <details><summary>Competências ({group.competences.length})</summary>
                <p className="meta">{group.competences.map(competence => formatMonthYear(`${competence}-01`)).join(', ')}</p></details>}
            </li>)}
          </ul></details>}
    </div>}

    <FoodProvisionSettings workspaceId={workspaceId} competence={selected ?? from} onSaved={() => setReload(value => value + 1)} />
    <IncomeForecastEditor workspaceId={workspaceId} from={from} onChanged={() => setReload(value => value + 1)} />
  </div>
}
