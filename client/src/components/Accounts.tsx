import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { Tag } from './ui/Tag'
import {
  ACCOUNT_INSTITUTION_MAX_LENGTH,
  ACCOUNT_NAME_MAX_LENGTH,
  accountTypeLabels,
  clearPrimaryAccount,
  createAccount,
  isBankAccount,
  setPrimaryAccount,
  getAccountBalance,
  getAccountFlows,
  getAccountProjection,
  listAccounts,
  toInput,
  updateAccount,
  type AccountBalance,
  type AccountFlow,
  type AccountFlows,
  type AccountProjection,
  type AccountInput,
  type AccountType,
  type FinancialAccount,
  type FinancialScope,
} from '../api/accounts'
import { isPluggyIntegrationAvailable } from '../api/pluggyIntegration'
import { PluggyAccountLinkForm } from './PluggyAccountLinkForm'
import { PluggyAccountPanel } from './PluggyIntegration'
import { AccountSummary, AccountsTable, type AccountFigures } from './AccountsTable'
import { useMediaQuery } from '../useMediaQuery'
type ResponsibleUserOption = { userId: string; displayName: string; isCurrentUser: boolean }
import { endOfMonth, todayInSaoPaulo } from '../dates'
import { decimalToInput, formatBrlDecimal, formatDate, isNegativeDecimal, parseAmount } from '../money'
import { FormTitle } from './ui/FormTitle'

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'Erro desconhecido.'
}

type ListState =
  | { kind: 'loading' }
  | { kind: 'loaded'; accounts: FinancialAccount[] }
  | { kind: 'error'; message: string }

/**
 * Contas da família selecionada. Todos os integrantes veem e editam as mesmas contas.
 * `balanceVersion` muda quando lançamentos são criados, editados ou cancelados em outra
 * seção: os saldos realizados são consultados de novo.
 */
export function Accounts({
  workspaceId,
  members,
  balanceVersion = 0,
  onOpenStatement,
}: {
  workspaceId: string
  members: ResponsibleUserOption[]
  balanceVersion?: number
  /** Abre Lançamentos filtrado (conta, mês e tipo Transferência). */
  onOpenStatement?: (filters: { from: string; to: string; accountId: string; type: 'Transfer' }) => void
}) {
  // No celular o resumo fica em cada conta: a tabela, com sete colunas, obrigaria a rolar para o lado.
  const compact = useMediaQuery('(max-width: 40rem)')
  const [list, setList] = useState<ListState>({ kind: 'loading' })
  const [includeInactive, setIncludeInactive] = useState(false)
  // Data-alvo da projeção: começa no último dia do mês atual (America/Sao_Paulo).
  const today = todayInSaoPaulo()
  const [through, setThrough] = useState(() => endOfMonth(today))
  const [reloadKey, setReloadKey] = useState(0)
  const [editing, setEditing] = useState<FinancialAccount | 'new' | null>(null)
  const [toggleError, setToggleError] = useState<string | null>(null)
  const [togglingId, setTogglingId] = useState<string | null>(null)
  // T09.3: origem Pluggy só aparece quando a integração está habilitada para este usuário/orçamento.
  const [integrationAvailable, setIntegrationAvailable] = useState(false)
  const [newOrigin, setNewOrigin] = useState<'Manual' | 'Pluggy'>('Manual')
  // Entradas e saídas do mês por conta (receitas/despesas e transferências separadas), calculadas na API.
  const [flows, setFlows] = useState<AccountFlows | null>(null)
  // Números que cada detalhe já carregou, reunidos na tabela (F2) sem consultar de novo; e quais detalhes estão abertos.
  const [figures, setFigures] = useState<Record<string, AccountFigures>>({})
  const report = useCallback((accountId: string, patch: AccountFigures) => setFigures((current) => ({ ...current, [accountId]: { ...current[accountId], ...patch } })), [])
  const [openIds, setOpenIds] = useState<ReadonlySet<string>>(new Set())
  const setOpen = (accountId: string, open: boolean) => setOpenIds((current) => {
    if (current.has(accountId) === open) return current
    const next = new Set(current); if (open) next.add(accountId); else next.delete(accountId); return next
  })
  const openDetail = (accountId: string) => { setOpen(accountId, true); document.getElementById(`account-${accountId}`)?.scrollIntoView?.({ block: 'start' }) }
  useEffect(() => {
    const controller = new AbortController()
    getAccountFlows(workspaceId, todayInSaoPaulo().slice(0, 7), controller.signal).then((value) => setFlows(Array.isArray(value?.accounts) ? value : null)).catch(() => { if (!controller.signal.aborted) setFlows(null) })
    return () => controller.abort()
  }, [workspaceId, reloadKey, balanceVersion])

  useEffect(() => {
    const controller = new AbortController()
    isPluggyIntegrationAvailable(workspaceId, controller.signal).then(available => { if (!controller.signal.aborted) setIntegrationAvailable(available) }).catch(() => undefined)
    return () => controller.abort()
  }, [workspaceId])

  useEffect(() => {
    const controller = new AbortController()
    listAccounts(workspaceId, includeInactive, controller.signal)
      .then((accounts) => setList({ kind: 'loaded', accounts }))
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setList({ kind: 'error', message: errorMessage(error) })
      })
    return () => controller.abort()
  }, [workspaceId, includeInactive, reloadKey])

  const reload = () => setReloadKey((n) => n + 1)

  const handleSaved = () => {
    setEditing(null)
    reload()
  }

  const handleToggleActive = async (account: FinancialAccount) => {
    const question = account.isActive
      ? account.isPrimary
        ? `A conta "${account.name}" é a conta principal. Ao desativá-la ela deixa de ser a principal e o orçamento fica sem conta principal até você escolher outra. Continuar?`
        : `Desativar a conta "${account.name}"? Ela deixa de aparecer na lista, mas o cadastro é preservado.`
      : `Reativar a conta "${account.name}"?`
    if (!window.confirm(question)) return

    setTogglingId(account.id)
    setToggleError(null)
    try {
      // Desativar a principal exige remover a condição de forma explícita (a API recusa o contrário).
      const input = account.isActive && account.isPrimary ? { ...toInput(account), isPrimary: false } : toInput(account)
      const result = await updateAccount(workspaceId, account.id, input, !account.isActive)
      if (!result.ok) setToggleError(Object.values(result.errors).flat()[0] ?? 'Não foi possível alterar a situação.')
      reload()
    } catch (error: unknown) {
      setToggleError(errorMessage(error))
    } finally {
      setTogglingId(null)
    }
  }

  const handlePrimary = async (account: FinancialAccount, makePrimary: boolean) => {
    const question = makePrimary
      ? `Definir "${account.name}" como a conta principal? A principal atual deixa de ser. Saldos e movimentações não mudam.`
      : `Remover a condição de conta principal de "${account.name}"? O orçamento fica sem conta principal.`
    if (!window.confirm(question)) return

    setTogglingId(account.id)
    setToggleError(null)
    try {
      const result = makePrimary ? await setPrimaryAccount(workspaceId, account.id) : await clearPrimaryAccount(workspaceId, account.id)
      if (!result.ok) setToggleError(Object.values(result.errors).flat()[0] ?? 'Não foi possível alterar a conta principal.')
      reload()
    } catch (error: unknown) {
      setToggleError(errorMessage(error))
    } finally {
      setTogglingId(null)
    }
  }

  if (editing === 'new' && integrationAvailable) {
    const manualAccounts = list.kind === 'loaded' ? list.accounts.filter((account) => (account.origin ?? 'Manual') === 'Manual' && account.isActive) : []
    return (
      <div className="accounts">
        <fieldset>
          <legend>Origem da conta</legend>
          <label className="checkbox"><input type="radio" name="account-origin" checked={newOrigin === 'Manual'} onChange={() => setNewOrigin('Manual')} /> Manual — eu informo os dados</label>
          <label className="checkbox"><input type="radio" name="account-origin" checked={newOrigin === 'Pluggy'} onChange={() => setNewOrigin('Pluggy')} /> Pluggy — integrar uma conta ou cartão do banco</label>
        </fieldset>
        {newOrigin === 'Pluggy'
          ? <PluggyAccountLinkForm workspaceId={workspaceId} manualAccounts={manualAccounts} onLinked={handleSaved} onCancel={() => setEditing(null)} />
          : <AccountForm workspaceId={workspaceId} members={members} account={null} onSaved={handleSaved} onCancel={() => setEditing(null)} />}
      </div>
    )
  }

  if (editing !== null) {
    return (
      <AccountForm
        workspaceId={workspaceId}
        members={members}
        account={editing === 'new' ? null : editing}
        onSaved={handleSaved}
        onCancel={() => setEditing(null)}
      />
    )
  }

  return (
    <div className="accounts">
      <div className="accounts__header">
        <div className="projection-target">
          <label htmlFor="projection-through">Projetar até</label>
          <input
            id="projection-through"
            type="date"
            value={through}
            min={today}
            onChange={(event) => setThrough(event.target.value || endOfMonth(today))}
          />
        </div>
        <button type="button" className="button--primary" onClick={() => { setNewOrigin('Manual'); setEditing('new') }}>
          Nova conta
        </button>
      </div>

      {toggleError && (
        <p className="field-error" role="alert">
          {toggleError}
        </p>
      )}
      {list.kind === 'loading' && <p className="status status--pending">Carregando contas…</p>}
      {list.kind === 'error' && <p className="status status--down">{list.message}</p>}
      {list.kind === 'loaded' && list.accounts.length === 0 && (
        <p className="meta">
          Nenhuma conta {includeInactive ? '' : 'ativa '}cadastrada. Exemplos: “Itaú PF”, “Itaú Empresas”, “Dinheiro”.
        </p>
      )}

      {!compact && list.kind === 'loaded' && list.accounts.length > 0 && <AccountsTable accounts={list.accounts} figures={figures} through={through} onOpen={openDetail} />}
      {list.kind === 'loaded' && list.accounts.length > 0 && (
        <ul className="account-list">
          {list.accounts.map((account) => (
            <li key={account.id} id={`account-${account.id}`} className={account.isActive ? 'account' : 'account account--inactive'}>
              <div className="account__title">
                <span className="account__name">{account.name}</span>
                <Tag>{account.financialScope}</Tag>
                <Tag>{account.origin === 'Pluggy' ? 'Origem: Pluggy' : 'Origem: Manual'}</Tag>
                {account.isPrimary && <Tag>Conta principal</Tag>}
              </div>
              {compact && <AccountSummary account={account} figures={figures[account.id]} through={through} />}
              <details className="account__detail" open={openIds.has(account.id)} onToggle={(event) => setOpen(account.id, event.currentTarget.open)}>
              <summary>Detalhes, conciliação e ações</summary>
              <dl className="account__details">
                <div>
                  <dt>Instituição</dt>
                  <dd>{account.institution ?? '—'}</dd>
                </div>
                <div>
                  <dt>Tipo</dt>
                  <dd>{accountTypeLabels[account.type]}</dd>
                </div>
                <div>
                  <dt>Responsável</dt>
                  <dd>{account.responsible?.displayName ?? 'Conjunta'}</dd>
                </div>
                <div>
                  <dt>Situação</dt>
                  <dd>{account.isActive ? 'Ativa' : 'Inativa'}</dd>
                </div>
              </dl>
              <OpeningBalanceSummary account={account} />
              {account.integration && (
                <PluggyAccountPanel workspaceId={workspaceId} linkId={account.integration.linkId} refreshKey={`${reloadKey}:${balanceVersion}`} onChanged={reload} onDetail={(link) => report(account.id, { link })} />
              )}
              <RealizedBalance workspaceId={workspaceId} accountId={account.id} refreshKey={`${reloadKey}:${balanceVersion}`} onLoaded={(balance) => report(account.id, { balance })} />
              <MonthFlows flow={flows?.accounts.find((item) => item.accountId === account.id) ?? null} period={flows} onOpenStatement={onOpenStatement} />
              <ProjectedBalance
                workspaceId={workspaceId}
                accountId={account.id}
                through={through}
                refreshKey={`${reloadKey}:${balanceVersion}`}
                onLoaded={(projection) => report(account.id, { projection })}
              />
              <div className="form__actions">
                <button type="button" onClick={() => setEditing(account)}>
                  Editar
                </button>
                {account.isPrimary ? (
                  <button type="button" onClick={() => void handlePrimary(account, false)} disabled={togglingId === account.id}>
                    Remover condição de principal
                  </button>
                ) : (
                  account.isActive && isBankAccount(account) && (
                    <button type="button" onClick={() => void handlePrimary(account, true)} disabled={togglingId === account.id}>
                      Definir como principal
                    </button>
                  )
                )}
                <button
                  type="button"
                  onClick={() => void handleToggleActive(account)}
                  disabled={togglingId === account.id}
                >
                  {account.isActive ? 'Desativar' : 'Reativar'}
                </button>
              </div>
              </details>
            </li>
          ))}
        </ul>
      )}
      <label className="checkbox">
        <input type="checkbox" checked={includeInactive} onChange={(event) => setIncludeInactive(event.target.checked)} />
        Mostrar contas inativas
      </label>
      {integrationAvailable && <p className="meta">Sincronização e conciliação dos cartões com o banco: Automação → Conexões.</p>}
    </div>
  )
}

/**
 * Saldo inicial configurado, nunca apresentado como saldo atual: ainda não há movimentações.
 * Sem configuração, diz isso explicitamente (não é zero).
 */
function OpeningBalanceSummary({ account }: { account: FinancialAccount }) {
  if (account.openingBalance === null || account.openingBalanceDate === null) {
    // Conta integrada: o saldo parte da referência bancária; não se pede saldo inicial manual.
    if (account.origin === 'Pluggy') return <p className="account__opening meta">Sem saldo inicial manual: o saldo parte da referência bancária (veja a conciliação acima).</p>
    return <p className="account__opening meta">Saldo inicial não informado</p>
  }
  return (
    <p className="account__opening">
      Saldo inicial em {formatDate(account.openingBalanceDate)}:{' '}
      <strong className={isNegativeDecimal(account.openingBalance) ? 'amount amount--negative' : 'amount'}>
        {formatBrlDecimal(account.openingBalance)}
      </strong>
      <span className="meta"> — no início do dia, antes das movimentações dessa data. Não é o saldo atual.</span>
    </p>
  )
}

type ProjectionState = { kind: 'loading' } | { kind: 'loaded'; projection: AccountProjection } | { kind: 'error'; message: string }

/**
 * Saldo projetado até a data-alvo, calculado pela API (saldo realizado de hoje + previsões pendentes vencidas e até
 * a data). Separado do saldo realizado. Os valores chegam como texto decimal e só são formatados: nada é somado
 * aqui. Indisponível nunca aparece como zero.
 */
function ProjectedBalance({
  workspaceId,
  accountId,
  through,
  refreshKey,
  onLoaded,
}: {
  workspaceId: string
  accountId: string
  through: string
  refreshKey: string
  onLoaded?: (projection: AccountProjection | null) => void
}) {
  const [state, setState] = useState<ProjectionState>({ kind: 'loading' })
  // O aviso à tabela não refaz a consulta: guarda-se a função mais recente.
  const onLoadedRef = useRef(onLoaded)
  useEffect(() => { onLoadedRef.current = onLoaded })

  useEffect(() => {
    const controller = new AbortController()
    getAccountProjection(workspaceId, accountId, through, controller.signal)
      .then((projection) => { setState({ kind: 'loaded', projection }); onLoadedRef.current?.(projection) })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) { setState({ kind: 'error', message: errorMessage(error) }); onLoadedRef.current?.(null) }
      })
    return () => controller.abort()
  }, [workspaceId, accountId, through, refreshKey])

  if (state.kind === 'loading') return <p className="account__projection meta">Calculando saldo projetado…</p>
  if (state.kind === 'error') return <p className="account__projection status status--down">{state.message}</p>

  const { projection } = state
  const { projectedBalance, overdueIncome, overdueExpense, plannedIncome, plannedExpense } = projection
  if (
    projectedBalance === null ||
    overdueIncome === null ||
    overdueExpense === null ||
    plannedIncome === null ||
    plannedExpense === null
  ) {
    return (
      <p className="account__projection account__balance--unavailable">
        Saldo projetado indisponível: depende do saldo realizado de hoje.
      </p>
    )
  }

  const negative = isNegativeDecimal(projectedBalance)
  return (
    <div className="account__projection">
      <p>
        Saldo projetado até {formatDate(projection.through)}:{' '}
        <strong className={negative ? 'amount amount--negative' : 'amount'}>{formatBrlDecimal(projectedBalance)}</strong>
        {negative && <span className="meta"> — projeção negativa: faltará dinheiro se as previsões se confirmarem.</span>}
      </p>
      <p className="meta">
        Previstas de {formatDate(projection.baseDate)} a {formatDate(projection.through)}: receitas{' '}
        {formatBrlDecimal(plannedIncome)} · despesas {formatBrlDecimal(plannedExpense)}
      </p>
      <p className="meta">
        Vencidas pendentes: receitas {formatBrlDecimal(overdueIncome)} · despesas {formatBrlDecimal(overdueExpense)}
      </p>
    </div>
  )
}

/**
 * Entradas e saídas do mês da conta (calculadas na API): receitas e despesas separadas das transferências recebidas e enviadas; os totais são a soma dos dois grupos.
 * Transferências entre contas próprias não são receita nem despesa e movimentam o saldo das duas contas.
 */
function MonthFlows({ flow, period, onOpenStatement }: { flow: AccountFlow | null; period: AccountFlows | null; onOpenStatement?: (filters: { from: string; to: string; accountId: string; type: 'Transfer' }) => void }) {
  if (!flow || !period) return null
  const hasRefunds = flow.refunds !== undefined && Number(flow.refunds) !== 0
  return (
    <div className="account__flows" aria-label={`Entradas e saídas de ${flow.name} no mês`}>
      <p className="meta">
        No mês ({formatDate(period.from)} a {formatDate(period.through)}): entradas de caixa <strong>{formatBrlDecimal(flow.totalInflows)}</strong> (receitas {formatBrlDecimal(flow.revenue ?? flow.income)}
        {hasRefunds && <> + devoluções {formatBrlDecimal(flow.refunds!)}</>} + transferências recebidas {formatBrlDecimal(flow.transfersReceived)}) · saídas de caixa <strong>{formatBrlDecimal(flow.totalOutflows)}</strong>{' '}
        (despesas e pagamentos {formatBrlDecimal(flow.expense)} + transferências enviadas {formatBrlDecimal(flow.transfersSent)})
      </p>
      <p className="meta">Transferências entre contas próprias não são receita nem despesa e movimentam o saldo das duas contas. Pagamento de fatura é saída de caixa; o consumo do cartão está nas compras.</p>
      {hasRefunds && <p className="meta">Devolução confirmada é crédito na conta, não receita: a Agenda e a Visão Geral a mostram à parte e ela reduz o consumo da despesa devolvida.</p>}
      {onOpenStatement && (
        <button type="button" onClick={() => onOpenStatement({ from: period.from, to: period.through, accountId: flow.accountId, type: 'Transfer' })}>
          Ver transferências desta conta no extrato
        </button>
      )}
    </div>
  )
}

type BalanceState = { kind: 'loading' } | { kind: 'loaded'; balance: AccountBalance } | { kind: 'error'; message: string }

/**
 * Saldo realizado até hoje, calculado pela API (saldo inicial + receitas − despesas não canceladas desde a
 * data de referência). Os valores chegam como texto decimal e são só formatados: nada é somado aqui.
 * Indisponível nunca aparece como zero.
 */
function RealizedBalance({ workspaceId, accountId, refreshKey, onLoaded }: { workspaceId: string; accountId: string; refreshKey: string; onLoaded?: (balance: AccountBalance | null) => void }) {
  const [state, setState] = useState<BalanceState>({ kind: 'loading' })
  const onLoadedRef = useRef(onLoaded)
  useEffect(() => { onLoadedRef.current = onLoaded })

  useEffect(() => {
    const controller = new AbortController()
    getAccountBalance(workspaceId, accountId, controller.signal)
      .then((balance) => { setState({ kind: 'loaded', balance }); onLoadedRef.current?.(balance) })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) { setState({ kind: 'error', message: errorMessage(error) }); onLoadedRef.current?.(null) }
      })
    return () => controller.abort()
  }, [workspaceId, accountId, refreshKey])

  if (state.kind === 'loading') return <p className="account__balance meta">Calculando saldo realizado…</p>
  if (state.kind === 'error') return <p className="account__balance status status--down">{state.message}</p>

  const { balance } = state
  if (
    balance.balance === null ||
    balance.totalIncome === null ||
    balance.totalExpense === null ||
    balance.totalTransferIn === null ||
    balance.totalTransferOut === null
  ) {
    const message =
      balance.unavailableReason === 'BeforeOpeningBalanceDate' && balance.openingBalanceDate
        ? `Saldo realizado indisponível: a data de referência do saldo inicial (${formatDate(balance.openingBalanceDate)}) é posterior a ${formatDate(balance.asOf)}.`
        : 'Saldo realizado indisponível. Configure o saldo inicial para calcular o saldo.'
    return <p className="account__balance account__balance--unavailable">{message}</p>
  }

  const negative = isNegativeDecimal(balance.balance)
  return (
    <div className="account__balance">
      <p>
        Saldo realizado até {formatDate(balance.asOf)}:{' '}
        <strong className={negative ? 'amount amount--negative' : 'amount'}>{formatBrlDecimal(balance.balance)}</strong>
        {negative && <span className="meta"> — saldo negativo: valor devido, não é crédito disponível.</span>}
      </p>
      {negative && balance.overdraftLimit == null && <p className="meta">Saldo negativo de {formatBrlDecimal(balance.balance)}. O limite de cheque especial não foi informado; o Saldo360 não afirma que exista limite contratado. Use “Editar” (Informar limite) para cadastrá-lo.</p>}
      {balance.overdraftLimit != null && <p className="meta">
        Cheque especial · Limite contratado {formatBrlDecimal(balance.overdraftLimit)}{balance.overdraftLimitSource === 'Bank' ? ' (informado pelo banco)' : ''} · usado pelo saldo calculado {balance.overdraftUsed == null ? 'indisponível' : formatBrlDecimal(balance.overdraftUsed)} · limite disponível estimado {balance.overdraftAvailable == null ? 'indisponível' : formatBrlDecimal(balance.overdraftAvailable)}
        {balance.overdraftExcess != null && balance.overdraftExcess !== '0.00' ? ` · acima do limite ${formatBrlDecimal(balance.overdraftExcess)}` : ''}
      </p>}
      {balance.openingSource === 'BalanceAnchor' && (
        <p className="meta">
          Saldo calculado a partir da referência bancária (saldo informado pelo banco) e dos movimentos consistentes, sem cadastro manual de saldo inicial. O histórico só existe a partir da data abaixo.
        </p>
      )}
      <p className="meta">
        Desde {balance.openingBalanceDate ? formatDate(balance.openingBalanceDate) : '—'}: receitas{' '}
        {formatBrlDecimal(balance.totalIncome)} · despesas {formatBrlDecimal(balance.totalExpense)}
      </p>
      <p className="meta">
        Transferências: recebidas {formatBrlDecimal(balance.totalTransferIn)} · enviadas{' '}
        {formatBrlDecimal(balance.totalTransferOut)}
      </p>
    </div>
  )
}

const emptyInput: AccountInput = {
  name: '',
  institution: null,
  type: 'Checking',
  financialScope: 'PF',
  responsibleUserId: null,
  openingBalance: null,
  openingBalanceDate: null,
  overdraftLimit: null,
  overdraftMonthlyRate: null,
  overdraftInterestDay: null,
}

function AccountForm({
  workspaceId,
  members,
  account,
  onSaved,
  onCancel,
}: {
  workspaceId: string
  members: ResponsibleUserOption[]
  account: FinancialAccount | null
  onSaved: () => void
  onCancel: () => void
}) {
  const [input, setInput] = useState<AccountInput>(account ? toInput(account) : emptyInput)
  // Texto digitado no valor (pt-BR); convertido sem arredondar só no envio.
  const [balanceText, setBalanceText] = useState(
    account?.openingBalance != null ? decimalToInput(account.openingBalance) : '',
  )
  const [overdraftText, setOverdraftText] = useState(
    account?.overdraftLimit != null ? decimalToInput(account.overdraftLimit) : '',
  )
  const [rateText, setRateText] = useState(account?.overdraftMonthlyRate != null ? decimalToInput(account.overdraftMonthlyRate) : '')
  const [interestDayText, setInterestDayText] = useState(account?.overdraftInterestDay != null ? String(account.overdraftInterestDay) : '')
  const [errors, setErrors] = useState<Record<string, string[]>>({})
  const [busy, setBusy] = useState(false)
  // Conta principal (T09.3.3): só conta bancária ativa; a escolha só é enviada quando muda.
  const [wantsPrimary, setWantsPrimary] = useState(account?.isPrimary === true)

  const set = <K extends keyof AccountInput>(field: K, value: AccountInput[K]) =>
    setInput((current) => ({ ...current, [field]: value }))

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const clientErrors: Record<string, string[]> = {}
    if (input.name.trim().length === 0) clientErrors.name = ['Informe o nome da conta.']

    // Valor e data juntos ou ambos em branco; mais de duas casas é erro, não arredondamento.
    const amount = parseAmount(balanceText, 'O saldo inicial')
    const date = input.openingBalanceDate || null
    if (amount.kind === 'invalid') clientErrors.openingBalance = [amount.message]
    else if (amount.kind === 'empty' && date)
      clientErrors.openingBalance = ['Informe o valor do saldo inicial ou remova a data de referência.']
    else if (amount.kind === 'ok' && !date) clientErrors.openingBalanceDate = ['Informe a data de referência do saldo inicial.']

    const overdraft = parseAmount(overdraftText, 'O limite de cheque especial')
    if (overdraft.kind === 'invalid') clientErrors.overdraftLimit = [overdraft.message]
    else if (overdraft.kind === 'ok' && overdraft.text.startsWith('-')) clientErrors.overdraftLimit = ['O limite de cheque especial não pode ser negativo.']

    // Taxa e dia do débito juntos ou ambos em branco; faixa e casas decimais são validadas na API.
    const rate = parseAmount(rateText, 'A taxa do cheque especial')
    const interestDay = interestDayText.trim()
    if (input.type !== 'Cash') {
      if (rate.kind === 'invalid') clientErrors.overdraftMonthlyRate = [rate.message]
      else if (rate.kind === 'empty' && interestDay) clientErrors.overdraftMonthlyRate = ['Informe a taxa do cheque especial ou remova o dia do débito.']
      if (interestDay && !/^([1-9]|1\d|2[0-8])$/.test(interestDay)) clientErrors.overdraftInterestDay = ['O dia do débito dos juros deve estar entre 1 e 28.']
      else if (!interestDay && rate.kind === 'ok') clientErrors.overdraftInterestDay = ['Informe o dia do débito dos juros.']
    }

    if (Object.keys(clientErrors).length > 0) {
      setErrors(clientErrors)
      return
    }

    setBusy(true)
    setErrors({})
    try {
      const payload: AccountInput = {
        ...input,
        institution: input.institution?.trim() || null,
        openingBalance: amount.kind === 'ok' ? amount.text : null,
        openingBalanceDate: date,
        overdraftLimit: input.type !== 'Cash' && overdraft.kind === 'ok' ? overdraft.text : null,
        overdraftMonthlyRate: input.type !== 'Cash' && rate.kind === 'ok' ? rate.text : null,
        overdraftInterestDay: input.type !== 'Cash' && interestDay ? Number(interestDay) : null,
      }
      const primaryNow = input.type !== 'Cash' && wantsPrimary
      if (primaryNow !== (account?.isPrimary === true)) payload.isPrimary = primaryNow
      const result = account
        ? await updateAccount(workspaceId, account.id, payload, account.isActive)
        : await createAccount(workspaceId, payload)
      if (result.ok) onSaved()
      else setErrors(result.errors)
    } catch (error: unknown) {
      setErrors({ form: [errorMessage(error)] })
    } finally {
      setBusy(false)
    }
  }

  const fieldError = (field: string) =>
    errors[field]?.[0] && (
      <p id={`account-${field}-error`} className="field-error" role="alert">
        {errors[field][0]}
      </p>
    )

  return (
    <form className="form accounts" onSubmit={handleSubmit} noValidate>
      <FormTitle>{account ? 'Editar conta' : 'Nova conta'}</FormTitle>

      <label htmlFor="account-name">Nome</label>
      <input
        id="account-name"
        value={input.name}
        onChange={(event) => set('name', event.target.value)}
        maxLength={ACCOUNT_NAME_MAX_LENGTH}
        placeholder="Ex.: Itaú PF, Itaú Empresas, Dinheiro"
        autoComplete="off"
        aria-invalid={Boolean(errors.name)}
        required
      />
      {fieldError('name')}

      <label htmlFor="account-institution">Instituição (opcional)</label>
      <input
        id="account-institution"
        value={input.institution ?? ''}
        onChange={(event) => set('institution', event.target.value)}
        maxLength={ACCOUNT_INSTITUTION_MAX_LENGTH}
        placeholder="Ex.: Itaú"
        autoComplete="off"
        aria-invalid={Boolean(errors.institution)}
      />
      {fieldError('institution')}

      <label htmlFor="account-type">Tipo</label>
      <select id="account-type" value={input.type} onChange={(event) => set('type', event.target.value as AccountType)}>
        {(Object.keys(accountTypeLabels) as AccountType[]).map((type) => (
          <option key={type} value={type}>
            {accountTypeLabels[type]}
          </option>
        ))}
      </select>
      {fieldError('type')}

      <label htmlFor="account-scope">Pessoa física ou jurídica</label>
      <select
        id="account-scope"
        value={input.financialScope}
        onChange={(event) => set('financialScope', event.target.value as FinancialScope)}
      >
        <option value="PF">PF — pessoa física</option>
        <option value="PJ">PJ — pessoa jurídica</option>
      </select>
      {fieldError('financialScope')}

      {input.type !== 'Cash' && (account?.isActive ?? true) && (
        <label className="checkbox" htmlFor="account-primary">
          <input id="account-primary" type="checkbox" checked={wantsPrimary} onChange={(event) => setWantsPrimary(event.target.checked)} /> Definir como conta principal
        </label>
      )}
      <label htmlFor="account-responsible">Responsável</label>
      <select
        id="account-responsible"
        value={input.responsibleUserId ?? ''}
        onChange={(event) => set('responsibleUserId', event.target.value || null)}
      >
        <option value="">Conjunta</option>
        {members.map((member) => (
          <option key={member.userId} value={member.userId}>
            {member.displayName}
            {member.isCurrentUser ? ' (você)' : ''}
          </option>
        ))}
      </select>
      {fieldError('responsibleUserId')}

      <fieldset className="opening-balance" aria-describedby="account-opening-help">
        <legend>Saldo inicial (opcional)</legend>
        <p id="account-opening-help" className="meta">
          Saldo da conta no <strong>início</strong> da data de referência, antes de qualquer movimentação desse dia.
          Pode ser negativo (por exemplo, cheque especial já utilizado) — não é o limite disponível nem o saldo atual.
          Para não informar, deixe valor e data em branco.
        </p>

        <label htmlFor="account-opening-balance">Valor (R$)</label>
        <input
          id="account-opening-balance"
          value={balanceText}
          onChange={(event) => setBalanceText(event.target.value)}
          inputMode="decimal"
          placeholder="Ex.: 1.234,56 ou -250,00"
          autoComplete="off"
          aria-invalid={Boolean(errors.openingBalance)}
          aria-describedby={errors.openingBalance ? 'account-openingBalance-error' : undefined}
        />
        {fieldError('openingBalance')}

        <label htmlFor="account-opening-balance-date">Data de referência</label>
        <input
          id="account-opening-balance-date"
          type="date"
          value={input.openingBalanceDate ?? ''}
          onChange={(event) => set('openingBalanceDate', event.target.value || null)}
          aria-invalid={Boolean(errors.openingBalanceDate)}
          aria-describedby={errors.openingBalanceDate ? 'account-openingBalanceDate-error' : undefined}
        />
        {fieldError('openingBalanceDate')}
      </fieldset>

      {input.type !== 'Cash' && <fieldset>
        <legend>Cheque especial</legend>
        <p className="meta">Informe o limite contratado. Deixe em branco se desconhecido; use zero se a conta explicitamente não possui limite.</p>
        <label htmlFor="account-overdraft-limit">Limite contratado (R$)</label>
        <input id="account-overdraft-limit" value={overdraftText} onChange={event => setOverdraftText(event.target.value)} inputMode="decimal"
          placeholder="Ex.: 20.000,00" aria-invalid={Boolean(errors.overdraftLimit)} aria-describedby={errors.overdraftLimit ? 'account-overdraftLimit-error' : undefined} />
        {fieldError('overdraftLimit')}
        <p className="meta">Com a taxa e o dia do débito, os juros e o IOF do uso do limite entram estimados no saldo projetado. Os dois estão no aplicativo do banco; deixe em branco para não estimar.</p>
        <label htmlFor="account-overdraft-rate">Taxa de juros (% ao mês)</label>
        <input id="account-overdraft-rate" value={rateText} onChange={event => setRateText(event.target.value)} inputMode="decimal" autoComplete="off"
          placeholder="Ex.: 8,00" aria-invalid={Boolean(errors.overdraftMonthlyRate)} aria-describedby={errors.overdraftMonthlyRate ? 'account-overdraftMonthlyRate-error' : undefined} />
        {fieldError('overdraftMonthlyRate')}
        <label htmlFor="account-overdraft-day">Dia do débito dos juros</label>
        <input id="account-overdraft-day" value={interestDayText} onChange={event => setInterestDayText(event.target.value)} inputMode="numeric" autoComplete="off"
          placeholder="Ex.: 15" aria-invalid={Boolean(errors.overdraftInterestDay)} aria-describedby={errors.overdraftInterestDay ? 'account-overdraftInterestDay-error' : undefined} />
        {fieldError('overdraftInterestDay')}
      </fieldset>}

      <p className="meta">Não informe agência, número de conta nem senhas: o Saldo360 não guarda esses dados.</p>
      {fieldError('form')}

      <div className="form__actions">
        <button type="submit" className="button--primary" disabled={busy}>
          {busy ? 'Salvando…' : 'Salvar'}
        </button>
        <button type="button" onClick={onCancel} disabled={busy}>
          Cancelar
        </button>
      </div>
    </form>
  )
}
