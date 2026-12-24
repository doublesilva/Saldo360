import { useEffect, useState, type FormEvent } from 'react'
import { createGoal, updateGoal, type FinancialGoal, type ReserveBase } from '../../api/goals'
import { toUserMessage } from '../../api/apiErrors'
import { decimalToInput, formatBrlDecimal, parseAmount } from '../../money'
import { FormTitle } from '../ui/FormTitle'
import { Segmented } from '../ui/Segmented'
import { goalTypeLabels, reserveReason } from './goalText'

type TargetMode = 'months' | 'amount'
const modes = [['months', 'Em meses'], ['amount', 'Em valor']] as const

/**
 * Criar ou editar um objetivo, em painel lateral (F9): Esc ou "Cancelar" fecham sem salvar. A reserva de emergência pode ter a meta em meses de despesa essencial (FINUX-64):
 * o valor sai do servidor e acompanha a média, então aqui não se calcula nem se digita o total.
 */
export function GoalForm({ workspaceId, goal, base, onDone, onCancel, onChooseEssentials }: {
  workspaceId: string; goal?: FinancialGoal; base: ReserveBase | null; onDone: () => void; onCancel: () => void; onChooseEssentials?: () => void
}) {
  const [name, setName] = useState(goal?.name ?? '')
  const [type, setType] = useState(goal?.goalType ?? 'Other')
  const [mode, setMode] = useState<TargetMode>(goal && goal.targetMonths == null ? 'amount' : 'months')
  const [months, setMonths] = useState(String(goal?.targetMonths ?? 6))
  const [amount, setAmount] = useState(goal && goal.targetMonths == null ? decimalToInput(goal.targetAmount) : '')
  const [priority, setPriority] = useState(goal?.priority ?? 'Medium')
  const [targetDate, setTargetDate] = useState(goal?.targetDate ?? '')
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const inMonths = type === 'EmergencyFund' && mode === 'months'

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    if (saving) return
    const parsed = inMonths ? null : parseAmount(amount)
    if (parsed && parsed.kind !== 'ok') { setError(parsed.kind === 'invalid' ? parsed.message : 'Informe o valor da meta.'); return }
    setSaving(true); setError(null)
    try {
      const body = { name, description: goal?.description ?? null, goalType: type, targetAmount: parsed?.text ?? null, targetMonths: inMonths ? Number(months) : null, targetDate: targetDate || null, priority }
      await (goal ? updateGoal(workspaceId, goal.id, body) : createGoal(workspaceId, body))
      onDone()
    } catch (cause) { setError(toUserMessage(cause)); setSaving(false) }
  }
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') onCancel() }
    window.addEventListener('keydown', onKey); return () => window.removeEventListener('keydown', onKey)
  }, [onCancel])

  return <aside className="goals__panel" role="dialog" aria-modal="false" aria-labelledby="goal-form-title"><form className="form" onSubmit={submit} aria-busy={saving}>
    <FormTitle as="h3" id="goal-form-title">{goal ? 'Editar objetivo' : 'Novo objetivo'}</FormTitle>
    <label htmlFor="goal-name">Nome</label><input id="goal-name" value={name} onChange={event => setName(event.target.value)} required />
    <label htmlFor="goal-type">Modalidade</label>
    <select id="goal-type" value={type} onChange={event => setType(event.target.value)}>{Object.entries(goalTypeLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select>
    {type === 'EmergencyFund' && <Segmented label="Como definir a meta" options={modes} value={mode} onChange={setMode} />}
    {inMonths ? <>
      <label htmlFor="goal-months">Meses de despesa essencial</label>
      <input id="goal-months" type="number" inputMode="numeric" min={1} max={36} step={1} value={months} onChange={event => setMonths(event.target.value)} required aria-describedby="goal-months-help" />
      <div id="goal-months-help">{base?.monthlyAverage
        ? <p className="meta">Sua média essencial é de {formatBrlDecimal(base.monthlyAverage)} por mês. O valor da meta acompanha essa média quando ela mudar.</p>
        : <p className="meta">{reserveReason(base?.reasons[0])} Enquanto não houver média, defina a meta em valor.</p>}</div>
      {!base?.monthlyAverage && onChooseEssentials && <button type="button" className="button--link" onClick={onChooseEssentials}>Escolher despesas essenciais</button>}
    </> : <><label htmlFor="goal-amount">Valor-alvo</label><input id="goal-amount" value={amount} onChange={event => setAmount(event.target.value)} inputMode="decimal" required /></>}
    <label htmlFor="goal-date">Prazo (opcional)</label><input id="goal-date" type="date" value={targetDate} onChange={event => setTargetDate(event.target.value)} />
    <label htmlFor="goal-priority">Prioridade</label>
    <select id="goal-priority" value={priority} onChange={event => setPriority(event.target.value)}><option value="Low">Baixa</option><option value="Medium">Média</option><option value="High">Alta</option></select>
    {error && <p className="field-error" role="alert">{error}</p>}
    <div className="form__actions"><button type="submit" className="button--primary" disabled={saving}>{saving ? 'Salvando…' : goal ? 'Salvar' : 'Criar objetivo'}</button><button type="button" onClick={onCancel}>Cancelar</button></div>
  </form></aside>
}
