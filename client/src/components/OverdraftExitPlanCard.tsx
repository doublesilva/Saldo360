import { SettingsLink } from './SettingsLink'
import { useCallback, useState } from 'react'
import { endOverdraftExitPlan, getOverdraftExitPlan, saveOverdraftExitPlan, type ExitPlanMonth, type ExitPlanOption, type OverdraftExitPlan, type PlanScopeChoice, type SavedExitPlan } from '../api/monthlyPlan'
import { formatMonthYear } from '../dates'
import { formatBrlDecimal, formatDate } from '../money'
import { OperationalError, OperationalLoading, OperationalUnavailable } from './OperationalFeedback'
import { shortMonth } from './overview/overviewText'
import { useLoad } from './overview/useLoad'
import { Tag, type TagTone } from './ui/Tag'

const month = (competence: string) => formatMonthYear(`${competence}-01`).toLowerCase()
const months = (count: number) => count === 1 ? '1 mês' : `${count} meses`

/**
 * FINUX-61: quanto reduzir por mês para a conta sair do cheque especial no mês escolhido, e o acompanhamento do plano salvo. Todo valor vem calculado do servidor.
 * O plano é uma meta: não cria lançamento nem muda orçamento.
 */
export function OverdraftExitPlanCard({ workspaceId, scope }: { workspaceId: string; scope: PlanScopeChoice }) {
  const consolidated = scope.kind === 'all'
  const accountId = scope.kind === 'account' ? scope.accountId : undefined
  const { load, retry } = useLoad(`${workspaceId}|${accountId ?? ''}`,
    useCallback((signal: AbortSignal) => getOverdraftExitPlan(workspaceId, accountId, signal), [workspaceId, accountId]), !consolidated)
  const [updated, setUpdated] = useState<OverdraftExitPlan | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const plan = updated ?? (load.state === 'loaded' ? load.data : null)
  const run = async (action: () => Promise<OverdraftExitPlan>) => {
    setBusy(true); setError(null)
    try { setUpdated(await action()) } catch (failure) { setError(failure) } finally { setBusy(false) }
  }

  return <section className="exit-plan" aria-labelledby="exit-plan-title" aria-busy={busy || undefined}>
    <h3 id="exit-plan-title">Plano de saída do cheque especial{plan && ` · ${plan.accountName}`}</h3>
    {consolidated ? <p className="meta">Escolha uma conta acima: o limite é de cada conta, não do consolidado.</p>
      : load.state === 'error' ? <OperationalError error={load.error} onRetry={retry} />
        : !plan ? <OperationalLoading>Calculando o plano de saída…</OperationalLoading>
          : <>
            {plan.saved && <Saved saved={plan.saved} busy={busy} onEnd={() => run(() => endOverdraftExitPlan(workspaceId, plan.accountId))} />}
            {plan.saved && plan.state === 'Ready' ? <details><summary>Recalcular com a projeção de hoje</summary><Planner plan={plan} busy={busy} onSave={option => run(() => saveOverdraftExitPlan(workspaceId, plan.accountId, option))} /></details>
              : <Planner plan={plan} busy={busy} onSave={option => run(() => saveOverdraftExitPlan(workspaceId, plan.accountId, option))} />}
            {error !== null && <OperationalError error={error} retryLabel="Atualizar os valores" onRetry={() => { setError(null); setUpdated(null); retry() }} />}
          </>}
  </section>
}

const fits: Record<ExitPlanOption['fit'], { label: string; tone: TagTone }> = {
  FreeSpending: { label: 'Cabe no gasto livre', tone: 'neutral' },
  Commitments: { label: 'Exige rever compromissos', tone: 'warning' },
  Unfeasible: { label: 'Inviável', tone: 'danger' },
}

function fitText({ fit }: ExitPlanOption, plan: OverdraftExitPlan): string {
  if (fit === 'FreeSpending') return 'A redução cabe no que ainda não está comprometido até as metas de cada mês.'
  if (fit === 'Commitments') return plan.basis === 'Targets' ? 'O gasto ainda livre não basta: também é preciso rever compromissos já assumidos.' : 'A redução precisa sair de gastos já previstos.'
  return plan.options.every(option => option.fit === 'Unfeasible')
    ? `Só reduzir gastos não basta em nenhum prazo dos próximos ${plan.horizonMonths} meses: a redução passa de todo o gasto previsto de pelo menos um mês. É preciso também aumentar a receita ou renegociar.`
    : 'A redução passa de todo o gasto previsto de pelo menos um mês até lá. Escolha um prazo maior.'
}

/** Começa pelo prazo mais curto que cabe no gasto livre; sem ele, pelo mais longo que ainda é possível. */
const suggested = (options: ExitPlanOption[]) => options.find(option => option.fit === 'FreeSpending') ?? options.filter(option => option.fit !== 'Unfeasible').at(-1) ?? options.at(-1)

function Planner({ plan, busy, onSave }: { plan: OverdraftExitPlan; busy: boolean; onSave: (option: ExitPlanOption) => void }) {
  const [picked, setPicked] = useState<string | null>(null)
  if (plan.state === 'Unavailable') return <OperationalUnavailable>Falta saldo projetado para calcular o plano desta conta.</OperationalUnavailable>
  if (plan.state === 'NoUse') return <p>A conta não deve usar o cheque especial nos próximos {plan.horizonMonths} meses.</p>
  if (plan.state === 'LeavingSoon') return <p>A conta já sai do cheque especial em {month(plan.naturalExit!)}, antes de uma redução nova fazer efeito.</p>
  const option = plan.options.find(item => item.exitMonth === picked) ?? suggested(plan.options)!
  const { label, tone } = fits[option.fit]
  const rhythm = plan.basis === 'Targets' ? 'gastando até as metas do orçamento' : 'só com o já conhecido'
  return <div className="exit-plan__planner">
    <p>Sem mudar nada, {rhythm}, {plan.naturalExit ? `a conta sai em ${month(plan.naturalExit)}` : `a conta não sai nos próximos ${plan.horizonMonths} meses`}.</p>
    <label className="exit-plan__choice">Quero sair em
      <select value={option.exitMonth} onChange={event => setPicked(event.target.value)} disabled={busy}>
        {plan.options.map(item => <option key={item.exitMonth} value={item.exitMonth}>{month(item.exitMonth)} · {months(item.cutMonths)} de redução{item.fit === 'Unfeasible' ? ' (inviável)' : ''}</option>)}
      </select></label>
    <div aria-live="polite">
      <dl className="exit-plan__result">
        <div><dt>Reduzir por mês</dt><dd className="exit-plan__main">{formatBrlDecimal(option.monthlyReduction)}</dd></div>
        <div><dt>Economia de juros e IOF em {plan.horizonMonths} meses</dt><dd>{option.interestSaved === null ? 'Indisponível' : formatBrlDecimal(option.interestSaved)}</dd></div>
        <div><dt>Primeiro mês fora do limite</dt><dd>{month(option.exitMonth)}</dd></div>
      </dl>
      <p className="exit-plan__fit"><Tag tone={tone}>{label}</Tag> {fitText(option, plan)}</p>
      {option.keepAfterExit && option.fit !== 'Unfeasible' && <p>Depois da saída, mantenha a redução: sem ela a conta volta ao limite.</p>}
    </div>
    {option.fit !== 'Unfeasible' && <button type="button" className="button--primary" disabled={busy} onClick={() => onSave(option)}>{busy ? 'Salvando…' : plan.saved ? 'Trocar pelo novo plano' : 'Salvar plano'}</button>}
    <details><summary>De que o cálculo depende</summary><ul className="exit-plan__premises">
      <li>A redução começa em {month(plan.startMonth)} e vale todo mês. Ela é sobre o ritmo de gasto acima, não sobre o que você gastou antes.</li>
      <li>O alívio de um mês só conta no seguinte: no cartão, ele chega no pagamento da fatura.</li>
      <li>Sair é passar o mês inteiro sem usar o limite e não voltar a usá-lo até o fim dos {plan.horizonMonths} meses.</li>
      <li>{plan.chargesIncluded ? <>Os juros e o IOF que deixam de ser cobrados já ajudam na saída, pela <SettingsLink>taxa cadastrada</SettingsLink>.</> : <>Juros e IOF não estão incluídos: falta <SettingsLink>informar a taxa do cheque especial</SettingsLink>.</>}</li>
      {plan.basis === 'Targets' && plan.monthsWithoutTargets.length > 0 && <li>Metas incompletas em {plan.monthsWithoutTargets.map(month).join(', ')}: parte dos novos gastos desses meses não é estimada.</li>}
      {plan.basis === 'Known' && <li>Sem metas para esta conta, novos gastos não são estimados e aumentam a redução necessária.</li>}
    </ul></details>
  </div>
}

const states: Record<ExitPlanMonth['state'], { label: string; tone: TagTone }> = {
  Done: { label: 'Dentro do plano', tone: 'neutral' }, Behind: { label: 'Acima do plano', tone: 'warning' }, InProgress: { label: 'Mês atual', tone: 'neutral' },
  Upcoming: { label: 'Previsto', tone: 'neutral' }, Unavailable: { label: 'Sem saldo', tone: 'warning' },
}

function Saved({ saved, busy, onEnd }: { saved: SavedExitPlan; busy: boolean; onEnd: () => void }) {
  const [confirming, setConfirming] = useState(false)
  return <div className="exit-plan__saved">
    <p>Reduzir <strong>{formatBrlDecimal(saved.monthlyReduction)}</strong> por mês desde {month(saved.startMonth)} para sair em <strong>{month(saved.exitMonth)}</strong>.</p>
    <p className="meta">Plano salvo em {formatDate(saved.savedOn)}{saved.interestSaved !== null && ` · economia estimada de ${formatBrlDecimal(saved.interestSaved)} em juros e IOF`}.</p>
    <table className="exit-plan__months">
      <caption>Uso do limite no fim de cada mês</caption>
      <thead><tr><th scope="col">Mês</th><th scope="col">Plano</th><th scope="col">Realizado</th></tr></thead>
      <tbody>{saved.months.map(item => <tr key={item.competence}><th scope="row"><abbr title={month(item.competence)}>{shortMonth(item.competence)}</abbr><Tag tone={states[item.state].tone}>{states[item.state].label}</Tag></th>
        <td>{formatBrlDecimal(item.plannedUsed)}</td>
        <td>{item.actualUsed === null ? '—' : formatBrlDecimal(item.actualUsed)}
          {item.state === 'InProgress' && item.actualUsed !== null && <small>hoje</small>}
          {item.state === 'Behind' && item.difference && <small>{formatBrlDecimal(item.difference)} a mais</small>}</td></tr>)}</tbody>
    </table>
    {confirming ? <p className="exit-plan__confirm">Encerrar o plano? Nenhum lançamento ou meta muda.
      <button type="button" disabled={busy} onClick={onEnd}>Encerrar</button><button type="button" disabled={busy} onClick={() => setConfirming(false)}>Manter</button></p>
      : <button type="button" disabled={busy} onClick={() => setConfirming(true)}>Encerrar plano</button>}
  </div>
}
