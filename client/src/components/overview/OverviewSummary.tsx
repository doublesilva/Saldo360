import type { ReactNode } from 'react'
import type { BudgetControl, FinancialDecision, MonthlyResult } from '../../api/overview'
import type { PlanActualDashboard } from '../../api/planActual'
import { formatDate } from '../../money'
import { OperationalError } from '../OperationalFeedback'
import type { Go } from './Overview'
import { LoadingNote, Skeleton } from './OverviewSkeleton'
import type { ResultBlock } from './OverviewResult'
import { barWidth, dateTime, explain, isZeroAmount, money, monthTitle, percentNow, percentText } from './overviewText'
import { CoverageLine, SourceLine } from './OverviewProvenance'
import { FinancialAmount } from '../FinancialAmount'

// T14.3 — topo da Visão Geral: os dois saldos em destaque, o que entrou como receita e o consumo do mês, e o orçamento PF com a barra. É só leitura: todo valor, percentual e
// "restam" vem do servidor. Na conta PF, o repasse recebido da PJ é receita e aparece destacado na legenda dela. Num mês futuro, o primeiro saldo é o de início do mês (projetado) e receitas e consumo são os previstos. O consumo é a perspectiva orçamentária (inclui compras no cartão) e por isso não é chamado de saída de caixa.

export function OverviewSummary({ competence, result, decision, plan, planLoading, control, repassePj = null, naoReceita = null, block, queriedAt, onNavigate, overdraft = null }: {
  /** Indicador de saída do cheque especial (só conta única no mês corrente); montado por quem tem a projeção de 12 meses. */
  overdraft?: ReactNode
  repassePj?: string | null; naoReceita?: string | null; queriedAt: number | null; competence: string; result: MonthlyResult | null; decision: FinancialDecision | null; plan: PlanActualDashboard | null; planLoading: boolean; control: BudgetControl | null; block: ResultBlock; onNavigate: Go
}) {
  // Enquanto o servidor não responde, o mês futuro já é reconhecido pela competência: os títulos não piscam com os do mês corrente.
  const kind = result?.periodKind ?? plan?.periodKind ?? (competence > currentCompetence() ? 'Future' : competence < currentCompetence() ? 'Past' : null)
  const past = kind === 'Past'
  // Mês futuro: o saldo do banco é de hoje e nada foi realizado ainda. A referência é o saldo com que o mês começa (fechamento projetado do mês anterior)
  // e as receitas e o consumo são os previstos.
  const future = kind === 'Future'
  const opening = plan ? plan.situation.projectedOpening ?? null : null
  const bank = decision?.context.bankBalance ?? null
  const closing = plan ? plan.situation.projectedClosing : undefined
  const loading = block.loading
  const ctx = decision?.context
  const month = monthTitle(competence)
  const partial = result?.state === 'Partial' || plan?.coverage.complete === false
  return <section className="ov-card ov-summary" aria-labelledby="ov-summary-title" aria-busy={loading || undefined}>
    <header className="ov-card__head">
      <h3 id="ov-summary-title">Resumo do mês</h3>
    </header>
    {block.error ? <OperationalError error={block.error} onRetry={block.retry} retryLabel="Recarregar o resumo" /> : <>
      <div className="ov-summary__balances">
        {future
          ? <Figure label={`Saldo projetado no fim de ${previousMonthName(competence)}`} loading={loading || planLoading} value={opening}
            caption={opening === null && !planLoading ? 'Ainda não é possível calcular' : `Saldo com que ${monthName(competence)} começa`} />
          // Mês encerrado: o saldo do banco é de hoje e não descreve o mês; a referência é o saldo com que ele abriu (fechamento do dia anterior ao dia 1º).
          : past ? <Figure label="Saldo de abertura" loading={loading || planLoading} value={opening}
            caption={opening === null && !planLoading ? 'Ainda não é possível calcular' : `Em ${formatDate(firstDay(competence))} · calculado pelos lançamentos`} />
          : <Figure label="Saldo bancário observado" loading={loading} value={bank}
            caption={bank === null ? 'O banco ainda não informou o saldo' : ctx?.bankObservedAt ? `Em ${dateTime(ctx.bankObservedAt)}` : ctx?.bankPositionDate ? `Em ${formatDate(ctx.bankPositionDate)}` : 'Data da posição indisponível'} />}
        <Figure label={past ? 'Saldo no fechamento' : 'Saldo projetado no fim do mês'} loading={loading || planLoading} value={closing ?? null}
          caption={closing == null && !planLoading ? explain(plan?.situation.reasons ?? [])[0] ?? 'Ainda não é possível calcular' : past ? `Em ${formatDate(lastDay(competence))} · calculado pelos lançamentos` : bridgeCaption(result)} />
        {!past && <Figure label="Menor saldo do mês" loading={loading} value={decision?.coverage.minimumBalance ?? null}
          caption={minimumCaption(decision)} />}
        {!past && <Figure label="Resultado de caixa do mês" loading={loading} value={result ? result.result.projected ?? null : null}
          caption={resultCaption(result, opening)} />}
        {overdraft}
      </div>
      <div className="ov-summary__flows">
        {future ? <>
          <Figure label="Receitas previstas" loading={loading} value={result ? result.budget.projectedIncome ?? null : null} tone="income" boxed />
          <Figure label="Consumo previsto" loading={loading} value={result ? result.budget.projectedConsumption ?? null : null} boxed />
        </> : <>
          <Figure label="Receitas recebidas" loading={loading} value={result ? result.budget.income : null} tone="income" boxed
            caption={incomeCaption(repassePj, naoReceita)} />
          <Figure label="Consumo realizado" loading={loading} value={result ? result.budget.consumption : null} boxed />
        </>}
      </div>
      {!loading && <details className="ov-details">
      <summary>{partial ? 'Cobertura parcial · ver motivos' : 'Origem dos dados'}</summary>
      <CoverageLine partial={partial} reasons={[...(result?.reasons ?? []), ...(plan?.coverage.reasons ?? [])]}
        extra={plan && plan.situation.unavailableAccounts > 0 ? [`${plan.situation.unavailableAccounts === 1 ? 'Uma conta ficou' : `${plan.situation.unavailableAccounts} contas ficaram`} fora do saldo projetado.`] : []} />
      <SourceLine source={decision?.context.source} updatedAt={decision?.context.lastSyncedAt} queriedAt={queriedAt} />
      </details>}
      <Budget control={control} loading={loading} month={month} queriedAt={queriedAt} onOpen={() => onNavigate('budgets', { competence })} />
    </>}
  </section>
}

const currentCompetence = () => { const now = new Date(); return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}` }
const monthFormat = new Intl.DateTimeFormat('pt-BR', { month: 'long' })
const monthName = (competence: string) => { const [y, m] = competence.split('-').map(Number); return monthFormat.format(new Date(y, m - 1, 1)) }
const pad = (n: number) => String(n).padStart(2, '0')
const firstDay = (competence: string) => `${competence}-01`
const lastDay = (competence: string) => { const [y, m] = competence.split('-').map(Number); return `${competence}-${pad(new Date(y, m, 0).getDate())}` }
const previousMonthName = (competence: string) => { const [y, m] = competence.split('-').map(Number); return monthFormat.format(new Date(y, m - 2, 1)) }

function Figure({ label, value, caption, loading, tone, boxed }: { label: string; value: string | null; caption?: string; loading: boolean; tone?: 'income'; boxed?: boolean }) {
  return <article className={`ov-figure${boxed ? ' ov-figure--boxed' : ''}`} aria-label={label}>
    <h4 className="ov-label">{label}</h4>
    {loading ? <><LoadingNote>{`Carregando ${label.toLowerCase()}`}</LoadingNote><Skeleton width="min(11rem, 80%)" height="2rem" /><Skeleton width="60%" height=".8rem" /></>
      : <>
        <FinancialAmount className="ov-figure__value" value={value} tone={tone} />
        {caption && <p className="ov-figure__caption">{caption}</p>}
      </>}
  </article>
}

function Budget({ control, loading, month, queriedAt, onOpen }: { control: BudgetControl | null; loading: boolean; month: string; queriedAt: number | null; onOpen: () => void }) {
  const total = control?.total ?? null
  const defined = total !== null && total.targetDefined && total.target !== null
  const exceeded = defined && total.status === 'Exceeded'
  return <div className="ov-summary__budget" role="group" aria-label="Orçamento PF do mês">
    <div className="ov-summary__budget-head">
      <h4>Orçamento PF do mês</h4>
      <span className="ov-meta">{loading ? '' : total === null ? 'Indisponível' : defined ? (isZeroAmount(total.target) ? 'Meta definida em R$ 0,00' : `${percentText(total.projectedPercent) ?? '—'} da meta`) : 'Meta não configurada'}</span>
    </div>
    {loading ? <Skeleton width="100%" height=".5rem" />
      : total === null ? <p className="ov-empty" data-unavailable>O orçamento não está disponível agora.</p>
        : <>
          {defined && <div className={`ov-track ov-track--thick${exceeded ? ' ov-track--over' : ''}`} role="progressbar" aria-label="Total previsto do orçamento PF" aria-valuemin={0} aria-valuemax={100}
            aria-valuenow={percentNow(total.projectedPercent)} aria-valuetext={`${percentText(total.projectedPercent) ?? 'sem percentual'} da meta`}><span className="ov-track__done" style={{ width: barWidth(total.projectedPercent) }} /></div>}
          <div className="ov-summary__budget-foot">
            <strong className="ov-mono"><span className="ov-muted">Consumo projetado</span> {money(total.projected)}{defined && <> <span className="ov-muted">· Meta</span> {money(total.target)}</>}</strong>
            <span className={exceeded ? 'ov-negative' : 'ov-muted'}>{!defined ? '' : exceeded ? `${money(total.excess)} acima da meta` : `Restam ${money(total.margin)}`}</span>
          </div>
          <details className="ov-details"><summary>{control?.state === 'Partial' ? 'Cobertura parcial do orçamento' : 'Escopo e origem do orçamento'}</summary>
          <p className="ov-meta">{`Todas as contas PF · ${month} · ${defined ? 'Meta mensal' : 'Sem meta'} · Independente da conta escolhida no topo`}</p>
          <CoverageLine partial={control?.state === 'Partial'} reasons={[...(control?.cards.reasons ?? []), ...(control?.outsideCards.reasons ?? []), ...(control?.notes ?? [])]} />
          <SourceLine source={control?.source} updatedAt={control?.dataUpdatedAt} queriedAt={queriedAt} />
          </details>
          <button type="button" className="ov-link" onClick={onOpen}>Ver orçamento ›</button>
        </>}
  </div>
}

/** Ponte entre o saldo de hoje e o fechamento (servidor): hoje + entradas − saídas até o fim do mês. Só quando a ponte fecha; senão nada é inventado. */
function bridgeCaption(result: MonthlyResult | null): string | undefined {
  const bridge = result?.bridge
  if (!bridge || bridge.state !== 'Complete' || bridge.observedBalance == null || bridge.inflowsAfter == null || bridge.outflowsAfter == null) return undefined
  return `Hoje ${money(bridge.observedBalance)} + entradas ${money(bridge.inflowsAfter)} − saídas ${money(bridge.outflowsAfter)}`
}

/**
 * Ponte entre o resultado do mês e o saldo (C5): o mês abre num saldo e o resultado o leva ao fechamento, por isso um resultado positivo convive com saldo negativo.
 * O resultado do orçamento (receitas − consumo) só aparece quando difere do de caixa.
 */
function resultCaption(result: MonthlyResult | null, opening: string | null): string | undefined {
  if (!result) return undefined
  const parts = [
    opening !== null ? `Abriu o mês em ${money(opening)}` : null,
    result.budget.projected != null && result.budget.projected !== result.result.projected ? `orçamento (receitas − consumo): ${money(result.budget.projected)}` : null,
  ].filter((part): part is string => part !== null)
  return parts.length > 0 ? parts.join(' · ') : undefined
}

/** Dia do menor saldo: só faz sentido numa conta; no consolidado cada conta tem o seu. */
function minimumCaption(decision: FinancialDecision | null): string | undefined {
  const coverage = decision?.coverage
  if (!coverage || coverage.minimumBalance == null) return coverage?.unavailableReason ? 'Ainda não é possível calcular' : undefined
  const single = coverage.accounts.length === 1 ? coverage.accounts[0] : null
  return single?.minimumDate ? `Em ${formatDate(single.minimumDate)}` : coverage.accounts.length > 1 ? 'No conjunto das contas' : undefined
}

/** Composição das receitas da PF: quanto delas é repasse da PJ (já somado) e, à parte, as entradas que não são receita (resgate, crédito do cartão para Pix). */
function incomeCaption(repassePj: string | null, naoReceita: string | null): string | undefined {
  const parts = [
    repassePj && !isZeroAmount(repassePj) ? `inclui ${money(repassePj)} de repasse da PJ` : null,
    naoReceita && !isZeroAmount(naoReceita) ? `+ ${money(naoReceita)} de entradas que não são receita (resgates, crédito para Pix)` : null,
  ].filter((part): part is string => part !== null)
  return parts.length > 0 ? parts.join('; ') : undefined
}
