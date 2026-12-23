import { useEffect, useState, type FormEvent } from 'react'
import { listAccounts, toInput, updateAccount, type FinancialAccount } from '../api/accounts'
import { toUserMessage } from '../api/apiErrors'
import { decimalToInput, formatBrlDecimal, parseAmount } from '../money'
import { OperationalError, OperationalLoading } from './OperationalFeedback'

type Load = { state: 'loading' } | { state: 'error'; error: unknown } | { state: 'loaded'; accounts: FinancialAccount[] }

const limitText = (account: FinancialAccount) => account.overdraftLimit == null ? 'Limite não cadastrado (vale o do banco, se ele informar)' : `Limite ${formatBrlDecimal(account.overdraftLimit)}`
const rateText = (account: FinancialAccount) => account.overdraftMonthlyRate == null ? 'sem taxa: juros e IOF não são estimados'
  : `juros de ${decimalToInput(account.overdraftMonthlyRate)}% ao mês, debitados no dia ${account.overdraftInterestDay}`

/** Limite, taxa e dia do débito dos juros, por conta bancária ativa. É o único lugar onde são definidos (FINUX-60); a API valida faixa e casas decimais. */
export function OverdraftTermsSettings({ workspaceId, onSaved }: { workspaceId: string; onSaved: () => void }) {
  const [load, setLoad] = useState<Load>({ state: 'loading' })
  const [reload, setReload] = useState(0)
  const [editing, setEditing] = useState<string | null>(null)
  useEffect(() => {
    const controller = new AbortController()
    listAccounts(workspaceId, false, controller.signal)
      .then(accounts => { if (!controller.signal.aborted) setLoad({ state: 'loaded', accounts: accounts.filter(account => account.isActive && account.type !== 'Cash') }) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setLoad({ state: 'error', error }) })
    return () => controller.abort()
  }, [workspaceId, reload])

  return <section className="card settings-terms" aria-labelledby="overdraft-terms-title">
    <h2 id="overdraft-terms-title">Cheque especial</h2>
    <p className="meta">Com a taxa e o dia do débito, os juros e o IOF do uso do limite entram estimados no saldo projetado. Os dois estão no aplicativo do banco.</p>
    {load.state === 'loading' && <OperationalLoading>Carregando as contas…</OperationalLoading>}
    {load.state === 'error' && <OperationalError error={load.error} onRetry={() => { setLoad({ state: 'loading' }); setReload(value => value + 1) }} />}
    {load.state === 'loaded' && (load.accounts.length === 0 ? <p>Nenhuma conta bancária ativa.</p> : <ul className="settings-terms__list">{load.accounts.map(account => <li key={account.id}>
      {editing === account.id
        ? <TermsForm workspaceId={workspaceId} account={account} onCancel={() => setEditing(null)} onSaved={() => { setEditing(null); setReload(value => value + 1); onSaved() }} />
        : <><p><strong>{account.name}</strong><span className="meta">{limitText(account)} · {rateText(account)}</span></p>
          <button type="button" aria-label={`Editar cheque especial de ${account.name}`} onClick={() => setEditing(account.id)}>Editar</button></>}
    </li>)}</ul>)}
  </section>
}

function TermsForm({ workspaceId, account, onSaved, onCancel }: { workspaceId: string; account: FinancialAccount; onSaved: () => void; onCancel: () => void }) {
  const [limit, setLimit] = useState(account.overdraftLimit != null ? decimalToInput(account.overdraftLimit) : '')
  const [rate, setRate] = useState(account.overdraftMonthlyRate != null ? decimalToInput(account.overdraftMonthlyRate) : '')
  const [day, setDay] = useState(account.overdraftInterestDay != null ? String(account.overdraftInterestDay) : '')
  const [errors, setErrors] = useState<Record<string, string[]>>({})
  const [busy, setBusy] = useState(false)

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    if (busy) return
    const invalid: Record<string, string[]> = {}
    const parsedLimit = parseAmount(limit, 'O limite de cheque especial')
    if (parsedLimit.kind === 'invalid') invalid.overdraftLimit = [parsedLimit.message]
    else if (parsedLimit.kind === 'ok' && parsedLimit.text.startsWith('-')) invalid.overdraftLimit = ['O limite de cheque especial não pode ser negativo.']
    // Taxa e dia do débito juntos ou ambos em branco.
    const parsedRate = parseAmount(rate, 'A taxa do cheque especial')
    const interestDay = day.trim()
    if (parsedRate.kind === 'invalid') invalid.overdraftMonthlyRate = [parsedRate.message]
    else if (parsedRate.kind === 'empty' && interestDay) invalid.overdraftMonthlyRate = ['Informe a taxa do cheque especial ou remova o dia do débito.']
    if (interestDay && !/^([1-9]|1\d|2[0-8])$/.test(interestDay)) invalid.overdraftInterestDay = ['O dia do débito dos juros deve estar entre 1 e 28.']
    else if (!interestDay && parsedRate.kind === 'ok') invalid.overdraftInterestDay = ['Informe o dia do débito dos juros.']
    setErrors(invalid)
    if (Object.keys(invalid).length > 0) return
    setBusy(true)
    try {
      // A API grava a conta inteira: parte da versão atual, para não desfazer uma mudança feita em Contas depois que esta tela abriu.
      const current = (await listAccounts(workspaceId, true)).find(item => item.id === account.id)
      if (!current) throw new Error('A conta não está mais disponível. Recarregue a página.')
      const result = await updateAccount(workspaceId, account.id, { ...toInput(current), overdraftLimit: parsedLimit.kind === 'ok' ? parsedLimit.text : null,
        overdraftMonthlyRate: parsedRate.kind === 'ok' ? parsedRate.text : null, overdraftInterestDay: interestDay ? Number(interestDay) : null }, current.isActive)
      if (result.ok) onSaved()
      else setErrors(result.errors)
    } catch (failure) { setErrors({ form: [toUserMessage(failure)] }) } finally { setBusy(false) }
  }
  const field = (name: string, label: string, value: string, change: (value: string) => void, mode: 'decimal' | 'numeric', placeholder: string) => <label>{label}
    <input className={name === 'overdraftLimit' ? 'private-value' : undefined} value={value} onChange={event => change(event.target.value)} inputMode={mode} autoComplete="off" placeholder={placeholder}
      aria-invalid={Boolean(errors[name])} aria-describedby={errors[name] ? `terms-${name}-error` : undefined} />
    {errors[name] && <span id={`terms-${name}-error`} className="field-error" role="alert">{errors[name][0]}</span>}</label>
  const others = Object.entries(errors).filter(([name]) => !['overdraftLimit', 'overdraftMonthlyRate', 'overdraftInterestDay'].includes(name)).flatMap(([, messages]) => messages)
  return <form className="form settings-terms__form" onSubmit={event => void submit(event)} noValidate aria-label={`Cheque especial de ${account.name}`}>
    <strong>{account.name}</strong>
    {field('overdraftLimit', 'Limite contratado (R$)', limit, setLimit, 'decimal', 'Ex.: 20.000,00')}
    <p className="meta">Deixe em branco se desconhecido; use zero se a conta não tem limite.</p>
    {field('overdraftMonthlyRate', 'Taxa de juros (% ao mês)', rate, setRate, 'decimal', 'Ex.: 8,00')}
    {field('overdraftInterestDay', 'Dia do débito dos juros', day, setDay, 'numeric', 'Ex.: 15')}
    {others.length > 0 && <p className="field-error" role="alert">{others.join(' ')}</p>}
    <div className="form__actions"><button type="submit" className="button--primary" disabled={busy}>{busy ? 'Salvando…' : 'Salvar'}</button><button type="button" disabled={busy} onClick={onCancel}>Cancelar</button></div>
  </form>
}
