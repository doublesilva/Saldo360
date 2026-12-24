import { useEffect, useRef, useState } from 'react'
import { archiveGoal, getGoalAvailability, getGoalSummary, getProgress, getReserveBase, listAllocations, listGoals, type FinancialGoal, type GoalAllocation, type GoalAvailability, type GoalProgress, type GoalSummary, type ReserveBase } from '../api/goals'
import { getCompositionItems } from '../api/overview'
import { formatBrlDecimal, isNegativeDecimal, isZeroDecimal } from '../money'
import { todayInSaoPaulo } from '../dates'
import { listAccounts, type FinancialAccount } from '../api/accounts'
import { toUserMessage } from '../api/apiErrors'
import { GoalCard } from './goals/GoalCard'
import { GoalDetails } from './goals/GoalDetails'
import { GoalForm } from './goals/GoalForm'
import { creditCostFrom, type CreditCost } from './goals/goalText'
import '../Goals.css'

/**
 * Objetivos financeiros: metas de ACUMULAÇÃO (quanto reservar até um alvo), não limites de gasto do orçamento. O valor alocado vem das alocações ativas
 * (aportes − retiradas); alocar não cria movimentação bancária nem soma ao saldo.
 */
export function FinancialGoals({ workspaceId, refreshKey = 0, onChanged, onNavigateToPlanning, onChooseEssentials, initialGoalId }: { workspaceId: string; refreshKey?: number; onChanged?: () => void; onNavigateToPlanning?: () => void; onChooseEssentials?: () => void; initialGoalId?: string }) {
  const [goals, setGoals] = useState<FinancialGoal[] | null>(null)
  const [progresses, setProgresses] = useState<Record<string, GoalProgress | null>>({})
  const [summary, setSummary] = useState<GoalSummary | null>(null)
  const [accounts, setAccounts] = useState<FinancialAccount[]>([])
  const [selected, setSelected] = useState<FinancialGoal | null>(null)
  const [progress, setProgress] = useState<GoalProgress | null>(null)
  const [allocations, setAllocations] = useState<GoalAllocation[]>([])
  const [availability, setAvailability] = useState<GoalAvailability[]>([])
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  // null: fechado; 'new': criar; um objetivo: editar.
  const [form, setForm] = useState<FinancialGoal | 'new' | null>(null)
  const [base, setBase] = useState<ReserveBase | null>(null)
  const [creditCost, setCreditCost] = useState<CreditCost>(null)
  const abort = useRef<AbortController | null>(null)
  const actionInFlight = useRef(false)
  const opened = useRef<string | null>(null)

  const open = async (goal: FinancialGoal) => {
    setSelected(goal)
    try {
      const [loadedProgress, loadedAllocations] = await Promise.all([getProgress(workspaceId, goal.id), listAllocations(workspaceId, goal.id)])
      setProgress(loadedProgress); setAllocations(loadedAllocations)
      setProgresses(current => ({ ...current, [goal.id]: loadedProgress }))
    } catch (cause) { setError(cause instanceof Error ? cause.message : 'Erro ao carregar detalhes') }
  }

  const load = () => {
    abort.current?.abort()
    const controller = new AbortController(); abort.current = controller
    Promise.all([listGoals(workspaceId, false, controller.signal), getGoalSummary(workspaceId, controller.signal), getGoalAvailability(workspaceId, controller.signal), listAccounts(workspaceId, false, controller.signal)])
      .then(async ([loadedGoals, loadedSummary, loadedAvailability, loadedAccounts]) => {
        setGoals(loadedGoals); setSummary(loadedSummary); setAvailability(loadedAvailability); setAccounts(loadedAccounts)
        // Um objetivo cujo progresso não carregou aparece como "indisponível", nunca como zero.
        const entries = await Promise.all(loadedGoals.map(async goal => [goal.id, await getProgress(workspaceId, goal.id, controller.signal).catch(() => null)] as const))
        if (!controller.signal.aborted) setProgresses(Object.fromEntries(entries))
        if (initialGoalId && opened.current !== initialGoalId) { const target = loadedGoals.find(goal => goal.id === initialGoalId); if (target) { opened.current = initialGoalId; void open(target) } }
      })
      .catch(cause => { if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : 'Erro ao carregar objetivos') })
    return () => controller.abort()
  }
  useEffect(load, [workspaceId, refreshKey])

  // Base da reserva e custo do crédito são complementares: se falharem, os objetivos continuam na tela com o motivo escrito.
  useEffect(() => {
    const controller = new AbortController()
    getReserveBase(workspaceId, controller.signal).then(setBase).catch(() => { if (!controller.signal.aborted) setBase(null) })
    return () => controller.abort()
  }, [workspaceId, refreshKey])
  const hasReserve = goals?.some(goal => goal.goalType === 'EmergencyFund' && goal.status === 'Active') ?? false
  // O custo é o da conta principal, como na Visão Geral aberta: o uso do limite se confere na mesma conta.
  const primaryId = accounts.find(account => account.isPrimary)?.id
  const usingCredit = availability.some(item => item.financialAccountId === primaryId && isNegativeDecimal(item.realizedBalance))
  useEffect(() => {
    if (!hasReserve) return
    const controller = new AbortController()
    getCompositionItems(workspaceId, todayInSaoPaulo().slice(0, 7), { kind: 'primary' }, 'OverdraftCost', controller.signal).catch(() => null)
      .then(items => { if (!controller.signal.aborted) setCreditCost(creditCostFrom(items, usingCredit)) })
    return () => controller.abort()
  }, [workspaceId, refreshKey, hasReserve, usingCredit])

  const action = async (fn: () => Promise<unknown>) => {
    if (actionInFlight.current) return
    actionInFlight.current = true; setBusy(true); setError(null)
    try { await fn(); onChanged?.(); load(); if (selected) void open(selected) } catch (cause) { setError(toUserMessage(cause)) } finally { actionInFlight.current = false; setBusy(false) }
  }

  const today = todayInSaoPaulo()
  return <section className="family-section goals" aria-labelledby="goals-title">
    <h2 id="goals-title">Objetivos financeiros</h2>
    <p className="meta">Objetivos são metas de acumulação: quanto você já reservou para um alvo. Eles são diferentes dos limites do Orçamento, que controlam quanto gastar. Reservar valor aqui não cria receita, despesa nem transferência.</p>
    {error && <p className="status status--down" role="alert">{error}</p>}
    <GoalSummaryView summary={summary} availability={availability} accounts={accounts} />
    <div className="goals__actions">
      <button type="button" className="button--primary" aria-haspopup="dialog" onClick={() => setForm('new')}>Novo objetivo</button>
      <button type="button" onClick={onNavigateToPlanning}>Ver Planejamento</button>
    </div>
    {form && <GoalForm key={form === 'new' ? 'new' : form.id} workspaceId={workspaceId} goal={form === 'new' ? undefined : form} base={base} onChooseEssentials={onChooseEssentials}
      onDone={() => { setForm(null); onChanged?.(); load(); if (selected) void open(selected) }} onCancel={() => setForm(null)} />}
    {goals === null ? (error ? null : <p className="status status--pending" role="status">Carregando objetivos…</p>)
      : goals.length === 0 ? <div className="empty-state goals__empty"><p>Nenhum objetivo cadastrado.</p>
        <p className="meta">Um objetivo diz quanto reservar para um alvo (reserva de emergência, viagem, carro) e, com prazo, quanto guardar por mês para chegar lá.</p>
        <button type="button" onClick={() => setForm('new')}>Criar o primeiro objetivo</button></div>
        : <ul className="goal-list">{goals.map(goal => <GoalCard key={goal.id} goal={goal} progress={progresses[goal.id] ?? null} today={today} selected={selected?.id === goal.id} base={base} creditCost={creditCost} onOpen={() => void open(goal)} />)}</ul>}
    {selected && <GoalDetails key={selected.id} workspaceId={workspaceId} goal={goals?.find(goal => goal.id === selected.id) ?? selected} progress={progress} allocations={allocations} accounts={accounts} busy={busy} base={base}
      onEdit={() => setForm(goals?.find(goal => goal.id === selected.id) ?? selected)} onChooseEssentials={onChooseEssentials} onAction={action} onReload={() => void open(selected)} onArchive={() => void action(() => archiveGoal(workspaceId, selected.id))} />}
  </section>
}

function GoalSummaryView({ summary, availability, accounts }: { summary: GoalSummary | null; availability: GoalAvailability[]; accounts: FinancialAccount[] }) {
  if (!summary) return <p className="status status--pending">Carregando resumo…</p>
  const name = (id: string) => accounts.find(account => account.id === id)?.name ?? 'Conta'
  const negative = availability.filter(item => isNegativeDecimal(item.unallocatedBalance))
  return <div className="card goal-summary">
    <p>Alocado a objetivos: {formatBrlDecimal(summary.allocatedToGoals)}</p>
    <p>Saldo realizado: {formatBrlDecimal(summary.realizedBalance)}</p>
    <p>Não alocado: {formatBrlDecimal(summary.unallocatedRealizedBalance)}</p>
    <p className="meta">O valor alocado faz parte do saldo realizado: é uma reserva dentro dele, não um valor a mais. Alocado + não alocado = saldo realizado.</p>
    {negative.map(item => <p key={item.financialAccountId} className="notice notice--warning" role="status">{negativeText(name(item.financialAccountId), item)}</p>)}
    {!summary.coverageComplete && negative.length === 0 && <p className="notice notice--warning" role="status">O saldo de alguma conta não pôde ser calculado por completo; os totais acima podem estar incompletos e não devem ser lidos como zero.</p>}
    <p>Ativos: {summary.activeGoals} · Pausados: {summary.pausedGoals} · Concluídos: {summary.completedGoals}</p>
    <ul>{availability.map(item => <li key={item.financialAccountId}>{name(item.financialAccountId)}: {formatBrlDecimal(item.unallocatedBalance)} não alocado</li>)}</ul>
  </div>
}

/** Por que o "não alocado" ficou negativo: a conta deve ao banco ou reservou mais do que tem. */
function negativeText(account: string, item: GoalAvailability): string {
  const reserved = isZeroDecimal(item.allocatedAmount) ? null : formatBrlDecimal(item.allocatedAmount)
  if (isNegativeDecimal(item.realizedBalance)) return `${account} está com saldo negativo (${formatBrlDecimal(item.realizedBalance)}): esse valor é devido ao banco e reduz o não alocado.${reserved ? ` Os ${reserved} reservados nela não têm saldo que os sustente.` : ''}`
  return `${account} tem ${reserved ?? formatBrlDecimal('0.00')} reservados, mais do que o saldo de ${formatBrlDecimal(item.realizedBalance)}. Registre uma retirada do objetivo ou reponha o saldo.`
}
