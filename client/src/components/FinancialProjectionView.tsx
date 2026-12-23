import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { ApiRequestError } from '../api/apiErrors'
import { getSixMonthPlan, type PlanScopeChoice, type SixMonthPlan } from '../api/monthlyPlan'
import type { PlanActualScope } from '../api/planActual'
import { getFinancialProjection, PROJECTION_HORIZONS, type FinancialProjection, type ProjectionHorizon, type ProjectionScenarioName } from '../api/projection'
import { formatMonthYear } from '../dates'
import { isNegativeDecimal } from '../money'
import { CompetenceInput } from './CompetenceInput'
import { FoodProvisionSettings } from './FoodProvisionSettings'
import { IncomeForecastEditor } from './IncomeForecastEditor'
import { OperationalError, OperationalLoading } from './OperationalFeedback'
import { BalanceChart } from './ProjectionCharts'
import { MonthEntriesBlock, PeriodEntriesBlock, useAgendaMonths } from './ProjectionAgenda'
import { PlanDetail, ProjectionDetail, ProjectionMonths } from './ProjectionPanels'
import { Segmented } from './ui/Segmented'
import { money } from './monthlyPlanText'
import { generalNotes, groupQuality, planRowOf, rowOf, scenarioHints, scenarioLabels } from './projectionText'

/** `plan` avalia a conta escolhida mês a mês; `projection` traz os dois cenários da conta PF (nulo com todas as contas ou sem contas PJ e PF). */
interface ProjectionData { plan: SixMonthPlan; projection: FinancialProjection | null }
type Load = { key: string; state: 'loading' } | { key: string; state: 'error'; error: unknown } | { key: string; state: 'loaded'; data: ProjectionData }

const loadProjection = async (workspaceId: string, from: string, months: number, scope: PlanScopeChoice, signal: AbortSignal): Promise<ProjectionData> => {
  const [plan, projection] = await Promise.all([
    getSixMonthPlan(workspaceId, from, scope, signal, months),
    scope.kind === 'all' ? null : getFinancialProjection(workspaceId, from, months, signal).catch((error: unknown) => {
      if (error instanceof ApiRequestError && error.status === 404) return null // sem conta PJ e PF não há os dois cenários; a conta continua projetada
      throw error
    }),
  ])
  return { plan, projection: projection && plan.scope.accountId === projection.pfAccountId ? projection : null }
}

/**
 * Projeção financeira: um gráfico e uma tabela do saldo ao fim de cada mês, por conta, um cenário por vez (FINUX-58). Os cenários são automáticos (só o já conhecido ou gastando
 * até as metas), não os "Cenários" configuráveis. O cenário até as metas é da conta PF das metas; as
 * outras contas mostram o já conhecido. Consome `monthly-plan/projection` e `monthly-plan/six-months`; o navegador só apresenta os valores e nunca grava nada ao consultar.
 */
export function FinancialProjectionView({ workspaceId, from, onFrom, scope, accountFilter, onScope, showRecovery = false, refreshKey, onNavigateToAgenda }: {
  workspaceId: string; from: string; onFrom: (competence: string) => void; scope: PlanScopeChoice; accountFilter: ReactNode; onScope: (choices: PlanActualScope) => void
  /** Aberta por "Ver recuperação": o resumo da saída do cheque especial vem em destaque e recebe o foco. */
  showRecovery?: boolean; refreshKey: number
  /** Abre a Agenda do mês na conta mostrada ('todas' = consolidado). */
  onNavigateToAgenda?: (competence: string, account: string) => void
}) {
  const [horizon, setHorizon] = useState<ProjectionHorizon>(showRecovery ? 13 : 6) // a saída costuma passar de seis meses
  const [chosen, setName] = useState<ProjectionScenarioName>('Current')
  const [picked, setPicked] = useState<string | null>(null)
  const [reload, setReload] = useState(0)
  const key = `${workspaceId}|${from}|${horizon}|${scope.kind}|${scope.accountId ?? ''}|${refreshKey}|${reload}`
  const [loaded, setLoaded] = useState<Load>({ key, state: 'loading' })
  const visible: Load = loaded.key === key ? loaded : { key, state: 'loading' }
  useEffect(() => {
    const controller = new AbortController()
    loadProjection(workspaceId, from, horizon, scope, controller.signal)
      .then(data => { if (!controller.signal.aborted) { setLoaded({ key, state: 'loaded', data }); onScope(data.plan.scope) } })
      .catch((error: unknown) => { if (!controller.signal.aborted) setLoaded({ key, state: 'error', error }) })
    return () => controller.abort()
  }, [workspaceId, from, horizon, scope, key]) // eslint-disable-line react-hooks/exhaustive-deps

  const data = visible.state === 'loaded' ? visible.data : null
  // Mantém a última projeção carregada na tela durante a recarga, para os filtros não piscarem vazios.
  const [last, setLast] = useState<ProjectionData | null>(null)
  useEffect(() => { if (data) setLast(data) }, [data])
  const shown = data ?? last
  const plan = shown?.plan
  const projection = shown?.projection ?? null
  const name: ProjectionScenarioName = projection ? chosen : 'Current'
  const known = name === 'Current' // risco, planejado e realizado são os do cenário já conhecido
  const scenario = projection?.scenarios.find(item => item.name === name)
  const planOf = (competence: string) => plan?.months.find(month => month.competence === competence)
  const integratedOf = (competence: string) => plan?.integrated?.months.find(month => month.competence === competence)
  const rows = scenario ? scenario.months.map(month => rowOf(month, known ? planOf(month.competence)?.risk ?? null : null)) : plan?.months.map(planRowOf) ?? []
  // Os meses e a conta vêm da projeção mostrada, para os dois blocos falarem do mesmo período mesmo durante uma recarga.
  const agenda = useAgendaMonths(workspaceId, plan?.months[0]?.competence ?? from, plan?.months.length ?? 0, plan?.scope.accountId ?? null, `${refreshKey}|${reload}`)
  const openAgenda = onNavigateToAgenda && plan ? (competence: string) => onNavigateToAgenda(competence, plan.scope.accountId ?? 'todas') : undefined
  const detail = (competence: string) => {
    const entries = known ? <MonthEntriesBlock competence={competence} load={agenda} /> : undefined
    const month = scenario?.months.find(item => item.competence === competence); const own = planOf(competence)
    if (month) return <ProjectionDetail month={month} plan={known ? own : undefined} integrated={known ? integratedOf(competence) : undefined} entries={entries} onOpenAgenda={openAgenda} />
    return own && <PlanDetail plan={own} integrated={integratedOf(competence)} entries={entries} onOpenAgenda={openAgenda} />
  }
  const selected = picked && rows.some(row => row.competence === picked) ? picked : null
  const groups = useMemo(() => groupQuality(scenario ? [scenario] : []), [scenario])
  const notes = useMemo(() => generalNotes(projection?.notes ?? [], groups), [projection, groups])
  const partial = scenario ? [...groups, ...notes].some(group => group.message.severity === 'partial') : plan?.months.some(month => !month.coverage.dataComplete)

  return <div className="monthly-plan proj">
    <div className="proj-filters" role="group" aria-label="Filtros da projeção">
      <label>A partir de<CompetenceInput value={from} onChange={onFrom} label="Competência inicial" /></label>
      <label>Horizonte
        <select aria-label="Horizonte" value={horizon} onChange={event => setHorizon(Number(event.target.value) as ProjectionHorizon)}>
          {PROJECTION_HORIZONS.map(value => <option key={value} value={value}>{value} meses</option>)}
        </select></label>
      {accountFilter}
      {(!shown || projection) && <Segmented label="Cenário" options={[['Current', scenarioLabels.Current], ['Ceilings', scenarioLabels.Ceilings]]} value={name} onChange={setName} />}
    </div>

    {!shown && visible.state === 'loading' && <OperationalLoading>Carregando a projeção financeira…</OperationalLoading>}
    {visible.state === 'error' && <OperationalError error={visible.error} onRetry={() => setReload(value => value + 1)} />}

    {plan && <div className={visible.state === 'loading' ? 'ov-stale proj-body' : 'proj-body'} aria-busy={visible.state === 'loading' || undefined}>
      {showRecovery && <RecoverySummary plan={plan} />}
      <p className="meta">{projection ? scenarioHints[name] : `Só o que o sistema já conhece${plan.scope.kind === 'all' ? ', com todas as contas somadas' : ''}. O cenário até as metas existe na conta pessoal das metas.`}</p>
      {partial && <p className="notice notice--warning" role="note">Projeção parcial: os valores mostram só o que o sistema conhece. {scenario ? 'Veja os avisos no fim da página.' : 'Abra o mês para ver o que falta.'}</p>}
      {known && <RiskSummary plan={plan} />}
      <BalanceChart scenario={scenario ?? { name, months: plan.months.map(month => ({ competence: month.competence, pf: { closing: month.closingBalance } })) }} title={scenario ? undefined : 'Saldo no fim de cada mês'} selected={selected} onSelect={setPicked} />
      <ProjectionMonths months={rows} detail={detail} selected={selected} onSelect={setPicked} />
      <p className="meta">Posição em {plan.asOf.split('-').reverse().join('/')}. Só leitura: nada é gravado nem executado.{visible.state === 'loaded' && rows.length < horizon ? ` A projeção alcança 36 meses a partir do mês corrente: aqui são ${rows.length}.` : ''}</p>

      {known && <PeriodEntriesBlock load={agenda} />}
      {known && <PeriodPlan plan={plan} />}
      {scenario && (groups.length + notes.length === 0 ? <p className="meta">Nenhum aviso: a cobertura é completa para o período consultado.</p>
        : <details className="proj-block proj-quality"><summary>Avisos sobre os dados ({groups.length + notes.length})</summary>
          <ul className="plan-card__notes">
            {[...groups, ...notes].map(group => <li key={group.code} data-severity={group.message.severity}>
              <strong>{group.message.severity === 'partial' ? 'Projeção parcial · ' : 'Informação · '}</strong>{group.message.text}
              {group.competences.length > 0 && <details><summary>Competências ({group.competences.length})</summary>
                <p className="meta">{group.competences.map(competence => formatMonthYear(`${competence}-01`)).join(', ')}</p></details>}
            </li>)}
          </ul></details>)}
    </div>}

    <FoodProvisionSettings workspaceId={workspaceId} competence={selected ?? from} onSaved={() => setReload(value => value + 1)} />
    <IncomeForecastEditor workspaceId={workspaceId} from={from} onChanged={() => setReload(value => value + 1)} />
  </div>
}

/** Os meses que pedem atenção, antes do gráfico. O risco é o avaliado pelo backend para a conta escolhida. */
function RiskSummary({ plan }: { plan: SixMonthPlan }) {
  const { highestRiskMonths } = plan.summary
  const unknown = plan.months.filter(month => month.risk === 'Unknown').length
  return <p role="status">{highestRiskMonths.length > 0
    ? <><strong>Meses de maior risco:</strong> {highestRiskMonths.map(month => formatMonthYear(`${month}-01`)).join(', ')}.</>
    : 'Nenhum mês com risco alto ou médio identificado.'}{unknown > 0 ? ` Em ${unknown} ${unknown === 1 ? 'mês' : 'meses'} faltam dados para avaliar o risco.` : ''}</p>
}

function PeriodPlan({ plan }: { plan: SixMonthPlan }) {
  const { summary } = plan
  const withoutFutureIncome = plan.months.some(month => month.periodKind === 'Future' && /^-?0+(\.0+)?$/.test(month.projectedIncome))
  return <details className="proj-block"><summary>Planejamento do período</summary>
    <p>{summary.monthsWithoutPlan} mês(es) sem planejamento · resultado projetado: <strong>{money(summary.projectedResult)}</strong>{summary.plannedResult !== null ? ` · planejado: ${money(summary.plannedResult)}` : ''}</p>
    <p className="meta">Aqui a compra no cartão conta no mês da fatura, como no Orçamento. Meses futuros mostram apenas os compromissos já conhecidos: nenhuma receita ou despesa é inventada para preencher o período. O plano é meta e não altera o saldo projetado.</p>
    {withoutFutureIncome && <p className="meta" role="note">Há meses futuros sem receitas cadastradas: o saldo projetado deles considera apenas despesas.</p>}
  </details>
}

/** Mesma regra da Visão Geral (FINUX-43): sai no primeiro mês positivo do início ao fim, sem volta ao negativo no período. Dado parcial não esconde a data, mas é dito. */
function recoveryText(plan: SixMonthPlan): string {
  const months = plan.months.filter(month => month.periodKind !== 'Past')
  if (months.length === 0 || months.some(month => month.minimumProjectedBalance === null)) return 'Falta saldo projetado em parte do período: ainda não dá para dizer quando a conta sai do cheque especial.'
  const lastNegative = months.findLastIndex(month => isNegativeDecimal(month.minimumProjectedBalance!))
  const partial = months.slice(0, lastNegative + 2).some(month => !month.coverage.dataComplete) ? ' Parte dos dados desse período está incompleta: a data pode mudar.' : ''
  const name = (index: number) => formatMonthYear(`${months[index].competence}-01`)
  if (lastNegative < 0) return `Só com o já conhecido, a conta não usa o cheque especial até ${name(months.length - 1)}.${partial}`
  if (lastNegative === months.length - 1) return `Só com o já conhecido, a conta ainda usa o cheque especial em ${name(lastNegative)}, o último mês do período.${partial}`
  return `Só com o já conhecido, a conta sai do cheque especial em ${name(lastNegative + 1)}.${partial}`
}

function RecoverySummary({ plan }: { plan: SixMonthPlan }) {
  const title = useRef<HTMLHeadingElement>(null)
  useEffect(() => { title.current?.focus(); title.current?.scrollIntoView?.({ block: 'start' }) }, [])
  return <section className="monthly-plan__summary monthly-plan__summary--highlight" aria-labelledby="recovery-summary-title">
    <h3 id="recovery-summary-title" ref={title} tabIndex={-1}>Recuperação do cheque especial · {plan.scope.accountName ?? 'Conta'}</h3>
    <p>{recoveryText(plan)}</p>
  </section>
}
