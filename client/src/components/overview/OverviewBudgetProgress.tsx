import type { BudgetControl, BudgetGroupStatus } from '../../api/overview'
import { useState, type ReactNode } from 'react'
import { OverviewBudgetCardDetails } from './OverviewBudgetCardDetails'
import { OverviewBudgetCategoryDetails } from './OverviewBudgetCategoryDetails'
import { OverviewBudgetOutsideDetails } from './OverviewBudgetOutsideDetails'
import { OperationalError, OperationalLoading } from '../OperationalFeedback'
import { barWidth, isZeroAmount, money, percentNow, percentText } from './overviewText'
import { CoverageLine, SourceLine } from './OverviewProvenance'

// Dashboard Folio — Orçamento mensal. Três barras (meta total, cartões e fora dos cartões) com o percentual PROJETADO, o total previsto sobre a meta e a diferença. Total previsto = efetivado +
// comprometido + estimado, e cartões e fora dos cartões são exclusivos: tudo isso, os percentuais, a margem e o excesso vêm prontos do servidor (resolvedor único de metas da T12.1).
// A meta de despesas fixas é uma perspectiva complementar dos mesmos gastos: aparece numa linha, nunca somada nem com barra própria.

const icons = {
  target: <svg className="ov-icon" viewBox="0 0 16 16" aria-hidden="true"><circle cx="8" cy="8" r="6.5" /><circle cx="8" cy="8" r="3.75" /><circle cx="8" cy="8" r="1" /></svg>,
  card: <svg className="ov-icon" viewBox="0 0 16 16" aria-hidden="true"><rect x="1.75" y="3.5" width="12.5" height="9" rx="1.5" /><path d="M1.75 6.5h12.5M4.5 10h2.5" /></svg>,
  wallet: <svg className="ov-icon" viewBox="0 0 16 16" aria-hidden="true"><path d="M13 5.5V4a1.5 1.5 0 0 0-1.5-1.5h-8A1.5 1.5 0 0 0 2 4v8a1.5 1.5 0 0 0 1.5 1.5h8A1.5 1.5 0 0 0 13 12v-1.5" /><path d="M14.25 5.5H10.5a2.5 2.5 0 0 0 0 5h3.75z" /></svg>,
}

interface Row { key: string; title: string; icon: keyof typeof icons; status: BudgetGroupStatus; target: string | null; realized: string; committed: string; estimated: string; projected: string; projectedPercent: string | null; margin: string | null; excess: string | null }

export function OverviewBudgetProgress({ control, fixedTarget, scopeLabel, monthLabel, workspaceId, competence, loading, error, retry, queriedAt, onOpenBudget, onOpenCards }: {
  queriedAt: number | null; control: BudgetControl | null; fixedTarget: string | null; scopeLabel: string; monthLabel: string; workspaceId: string; competence: string; loading: boolean; error: unknown; retry: () => void; onOpenBudget: () => void; onOpenCards: () => void
}) {
  return <section className="ov-card ov-budget" aria-labelledby="ov-budget-title">
    <header className="ov-card__head"><div><h3 id="ov-budget-title">Orçamento mensal</h3><p className="ov-meta">{monthLabel}{scopeLabel ? ` · ${scopeLabel}` : ''}</p></div>
      <button type="button" className="ov-link" onClick={onOpenBudget}>Ver detalhes ›</button></header>
    {error ? <OperationalError error={error} onRetry={retry} retryLabel="Recarregar" />
      : !control ? loading ? <OperationalLoading>Carregando o orçamento…</OperationalLoading> : <p className="ov-empty">O orçamento não está disponível.</p>
        : <Body control={control} fixedTarget={fixedTarget} queriedAt={queriedAt} onOpenBudget={onOpenBudget} workspaceId={workspaceId} competence={competence} onOpenCards={onOpenCards} />}
  </section>
}

function Body({ control, fixedTarget, queriedAt, onOpenBudget, workspaceId, competence, onOpenCards }: { control: BudgetControl; fixedTarget: string | null; queriedAt: number | null; onOpenBudget: () => void; workspaceId: string; competence: string; onOpenCards: () => void }) {
  const { total, cards, outsideCards } = control
  const rows: Row[] = [
    { ...total, key: 'total', title: 'Meta total', icon: 'target' },
    ...(cards.state === 'NoCards' ? [] : [{ ...cards, key: 'cards', title: 'Cartões de crédito', icon: 'card' as const }]),
    { ...outsideCards, key: 'outside', title: 'Despesas fora dos cartões', icon: 'wallet' },
  ]
  // A meta é global: numa conta isolada só o consumo aparece, sem percentual de atingimento.
  const global = !control.targetsAttributable
  // Accordion: no máximo um detalhamento aberto por vez (categorias da Meta total, cartões ou despesas fora dos cartões). Ambos começam recolhidos e o resumo financeiro fica sempre visível.
  const [open, setOpen] = useState<'total' | 'cards' | 'outside' | null>(null)
  const toggle = (key: 'total' | 'cards' | 'outside') => setOpen(current => current === key ? null : key)
  const panel = (row: Row): Panel | null => global ? null
    : row.key === 'total' ? { open: open === 'total', onToggle: () => toggle('total'), hint: 'ver despesas por categoria', content: <OverviewBudgetCategoryDetails id="ov-card-details-total" workspaceId={workspaceId} competence={competence} /> }
      : row.key === 'cards' ? { open: open === 'cards', onToggle: () => toggle('cards'), hint: null, content: <OverviewBudgetCardDetails id="ov-card-details-cards" workspaceId={workspaceId} competence={competence} onOpenCards={onOpenCards} /> }
        : row.key === 'outside' ? { open: open === 'outside', onToggle: () => toggle('outside'), hint: null, content: <OverviewBudgetOutsideDetails id="ov-card-details-outside" workspaceId={workspaceId} competence={competence} /> } : null
  return <>
    <ul className="ov-goal-rows">{rows.map(row => <GoalRow key={row.key} row={row} global={global} panel={panel(row)} />)}</ul>
    <details className="ov-details">
    <summary>{control.state === 'Partial' ? 'Cobertura parcial · ver detalhes' : 'Como o orçamento é calculado'}</summary>
    <p className="ov-meta">Meta, realizado, comprometido e estimado: o disponível e os percentuais consideram o projetado (realizado + comprometido + estimado).</p>
    <CoverageLine partial={control.state === 'Partial'} reasons={[...control.cards.reasons, ...control.outsideCards.reasons, ...control.notes]} />
    <SourceLine source={control.source} updatedAt={control.dataUpdatedAt} queriedAt={queriedAt} />
    <p className="ov-meta">O orçamento PF considera todas as contas PF, independentemente da conta escolhida no topo. Pagamentos de fatura não entram como novo consumo.</p>
    {global && <p className="ov-meta">A meta mensal vale para todas as contas: aqui aparece só o consumo desta conta.</p>}
    </details>
    {!global && !total.targetDefined && <button type="button" onClick={onOpenBudget}>Configurar orçamento</button>}
    {!global && fixedTarget !== null && <p className="ov-budget__fixed"><span>Meta complementar: despesas fixas</span><strong className="ov-mono">{money(fixedTarget)}</strong></p>}
  </>
}

interface Panel { open: boolean; onToggle: () => void; hint: string | null; content: ReactNode }

function GoalRow({ row, global, panel }: { row: Row; global: boolean; panel: Panel | null }) {
  const tone = global || row.target === null ? 'none' : row.status === 'Exceeded' ? 'over' : 'within'
  const difference = global ? 'Meta global' : row.target === null ? 'Meta não configurada'
    : `${isZeroAmount(row.target) ? 'Meta zero · ' : ''}${row.status === 'Exceeded' ? `${money(row.excess)} acima da meta` : `${money(row.margin)} abaixo da meta`}`
  return <li className={`ov-goal-row ov-goal-row--${tone}`} aria-label={row.title}>
    <span className="ov-goal-row__icon">{icons[row.icon]}</span>
    <div className="ov-goal-row__body">
      <div className="ov-goal-row__head">{panel
        ? <button type="button" className="ov-goal-row__toggle" aria-expanded={panel.open} aria-controls={`ov-card-details-${row.key}`} onClick={panel.onToggle}><strong>{row.title}</strong>{panel.hint && <span className="visually-hidden">: {panel.hint}</span>}<span className="ov-goal-row__chevron" aria-hidden="true">{panel.open ? '▴' : '▾'}</span></button>
        : <strong>{row.title}</strong>}
        <span className="ov-goal-row__pct">{tone === 'none' ? '' : percentText(row.projectedPercent) ?? '—'}</span></div>
      <div className="ov-track ov-track--thick" role="progressbar" aria-label={`Total previsto de ${row.title}`} aria-valuemin={0} aria-valuemax={100}
        aria-valuenow={tone === 'none' ? 0 : percentNow(row.projectedPercent)} aria-valuetext={tone === 'none' ? difference : `${percentText(row.projectedPercent) ?? 'sem percentual'} da meta`}>
        {tone !== 'none' && <span className="ov-track__done" style={{ width: row.projectedPercent !== null ? barWidth(row.projectedPercent) : row.status === 'Exceeded' ? '100%' : '0%' }} />}</div>
      <div className="ov-goal-row__foot">
        <span className="ov-mono">{money(row.projected)}{tone !== 'none' && <> / {money(row.target)}</>}</span>
        <span className="ov-goal-row__diff">{difference}</span></div>
      <dl className="ov-goal-row__parts" aria-label={`Composição de ${row.title}`}>
        <div><dt>Consumo realizado</dt><dd className="ov-mono">{money(row.realized)}</dd></div>
        <div><dt>Consumo comprometido</dt><dd className="ov-mono">{money(row.committed)}</dd></div>
        <div><dt>Consumo estimado</dt><dd className="ov-mono">{money(row.estimated)}</dd></div>
      </dl>
      {panel?.open && panel.content}
    </div>
  </li>
}
