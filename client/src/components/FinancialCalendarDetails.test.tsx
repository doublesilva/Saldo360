import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { FinancialAccount } from '../api/accounts'
import type { FinancialCategory } from '../api/categories'
import type { FinancialCalendarBalanceResponse, FinancialCalendarItem, FinancialCalendarResponse } from '../api/financialCalendar'
import type { PlannedTransaction } from '../api/planned'
import type { FinancialTransaction } from '../api/transactions'
import { FinancialCalendarPage } from './FinancialCalendar'
import { FinancialCalendarDetails } from './FinancialCalendarDetails'

type Call = { url: string; init?: RequestInit }

const account = (id: string, name: string, isActive = true): FinancialAccount => ({
  id,
  name,
  institution: null,
  type: 'Checking',
  financialScope: 'PF',
  responsible: null,
  openingBalance: '1000.00',
  openingBalanceDate: '2026-01-01',
  isActive,
  currency: 'BRL',
  createdAt: '2026-01-01T00:00:00Z',
})

const itau = account('acc-itau', 'Itaú PF')
const inactiveAccount = account('acc-old', 'Conta histórica', false)
const incomeCategory: FinancialCategory = { id: 'cat-income', name: 'Salário', type: 'Income', isActive: true, createdAt: '2026-01-01T00:00:00Z' }
const expenseCategory: FinancialCategory = { id: 'cat-expense', name: 'Moradia', type: 'Expense', isActive: true, createdAt: '2026-01-01T00:00:00Z' }
const inactiveCategory: FinancialCategory = { id: 'cat-old', name: 'Categoria antiga', type: 'Expense', isActive: false, createdAt: '2026-01-01T00:00:00Z' }

const standalone: FinancialTransaction = {
  id: 'tx-standalone',
  type: 'Income',
  amount: '5000.00',
  transactionDate: '2026-12-15',
  description: 'Salário recebido',
  account: itau,
  category: incomeCategory,
  isCancelled: false,
  currency: 'BRL',
  createdAt: '2026-12-15T12:00:00Z',
  updatedAt: null,
  cancelledAt: null,
  plannedTransactionId: null,
}

const linked: FinancialTransaction = {
  ...standalone,
  id: 'tx-linked',
  type: 'Expense',
  amount: '800.00',
  description: 'Aluguel realizado',
  category: expenseCategory,
  plannedTransactionId: 'planned-linked',
}

const overdue: PlannedTransaction = {
  id: 'planned-overdue',
  type: 'Expense',
  amount: '10.05',
  currentAmount: '10.05',
  situation: 'Overdue',
  dueDate: '2026-12-10',
  description: 'Conta vencida',
  account: itau,
  category: expenseCategory,
  status: 'Pending',
  realization: null,
  isCancelled: false,
  currency: 'BRL',
  createdAt: '2026-11-01T00:00:00Z',
  updatedAt: null,
  cancelledAt: null,
}

const pending: PlannedTransaction = {
  ...overdue,
  id: 'planned-pending',
  amount: '1234.56',
  currentAmount: '1234.56',
  situation: 'Pending',
  dueDate: '2026-12-20',
  description: 'Aluguel previsto',
  account: inactiveAccount,
  category: inactiveCategory,
}

function calendarItem(value: FinancialTransaction | PlannedTransaction, status?: FinancialCalendarItem['status']): FinancialCalendarItem {
  const planned = 'dueDate' in value
  return {
    id: value.id,
    source: planned ? 'PlannedTransaction' : 'Transaction',
    status: status ?? (planned ? 'Pending' : 'Realized'),
    type: value.type,
    amount: value.amount,
    date: planned ? value.dueDate : value.transactionDate,
    description: value.description,
    account: value.account,
    category: value.category,
    currency: value.currency,
    plannedTransactionId: planned ? null : value.plannedTransactionId,
    allowedActions: planned ? ['Realize', 'Edit', 'Cancel'] : value.plannedTransactionId ? ['UndoRealization', 'ViewOrigin'] : ['Edit', 'Cancel'],
  }
}

function balance(openingBalance = '1000.00'): FinancialCalendarBalanceResponse {
  return {
    from: '2026-12-01',
    through: '2026-12-31',
    accountId: null,
    openingBalance,
    unavailableReason: null,
    days: [{
      date: '2026-12-15',
      kind: 'Projected',
      income: '5000.00',
      expense: '800.00',
      transferIn: '0.00',
      transferOut: '0.00',
      closingBalance: '5200.00',
      hasOverduePending: true,
      isNegative: false,
      chartPosition: 500,
      unavailableReason: null,
    }],
    risk: { minimumProjectedBalance: '5200.00', firstNegativeProjectedDate: null, endingProjectedBalance: '5200.00' },
  }
}

function calendar(items: FinancialCalendarItem[], changed: boolean): FinancialCalendarResponse {
  return {
    from: '2026-12-01',
    through: '2026-12-31',
    items,
    summary: {
      realizedIncome: '5000.00',
      realizedExpense: changed ? '999.99' : '800.00',
      pendingIncome: '0.00',
      pendingExpense: '1244.61',
      overdueIncome: '0.00',
      overdueExpense: '10.05',
    },
  }
}

function mockApi() {
  const calls: Call[] = []
  const state = { changed: false, linkedCancelled: false, failNextAction: false, conflict: false, noActions: false, cancelledDetail: false }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    calls.push({ url, init })

    if (url === '/auth/csrf') return Response.json({ token: 'csrf-token' })
    if (/\/accounts(?:\?|$)/.test(url)) return Response.json([itau, inactiveAccount])
    if (/\/categories(?:\?|$)/.test(url)) return Response.json([incomeCategory, expenseCategory, inactiveCategory])

    if (url.includes('/credit-cards/invoice-overview')) return Response.json({ competence: '2026-12', today: '2026-12-10', cards: [], obligation: '0.00', paid: '0.00', remaining: '0.00', coverage: { complete: true, reasons: [] } })
    if (url.includes('/financial-calendar/balances?')) return Response.json(balance(state.changed ? '777.77' : '1000.00'))
    if (url.includes('/financial-calendar?')) {
      const currentItems = state.linkedCancelled
        ? [calendarItem(standalone), calendarItem({ ...overdue, id: 'planned-linked', dueDate: '2026-12-15', description: 'Aluguel reaberto', amount: '800.00' }), calendarItem(overdue, 'Overdue'), calendarItem(pending)]
        : [calendarItem(standalone), calendarItem(linked), calendarItem(overdue, 'Overdue'), calendarItem(pending)]
      return Response.json(calendar(state.noActions ? currentItems.map(item => ({ ...item, allowedActions: [] })) : currentItems, state.changed))
    }

    if (method === 'GET' && url.endsWith('/transactions/tx-standalone')) return Response.json(standalone)
    if (method === 'GET' && url.endsWith('/transactions/tx-linked')) return Response.json(linked)
    if (method === 'GET' && url.endsWith('/planned-transactions/planned-linked')) return Response.json({ ...overdue, id: 'planned-linked', status: 'Realized' })
    if (method === 'GET' && url.endsWith('/planned-transactions/planned-overdue')) return Response.json(state.cancelledDetail ? { ...overdue, status: 'Cancelled', isCancelled: true } : overdue)
    if (method === 'GET' && url.endsWith('/planned-transactions/planned-pending')) return Response.json(pending)

    if (method === 'POST' && url.endsWith('/planned-overdue/cancel') && state.conflict) return Response.json({ title: 'Previsão já realizada em outra sessão.' }, { status: 409 })
    if (method !== 'GET' && state.failNextAction) {
      state.failNextAction = false
      return new Response(null, { status: 503 })
    }
    if (method === 'POST' && url.endsWith('/planned-transactions/planned-pending/realize')) {
      const body = JSON.parse(String(init?.body)) as { amount: string; transactionDate: string }
      state.changed = true
      return Response.json({ ...linked, id: 'tx-realized', amount: body.amount, transactionDate: body.transactionDate, plannedTransactionId: pending.id }, { status: 201 })
    }
    if (method === 'PUT' && url.endsWith('/planned-transactions/planned-pending')) {
      const body = JSON.parse(String(init?.body)) as { description: string }
      state.changed = true
      return Response.json({ ...pending, description: body.description })
    }
    if (method === 'POST' && url.endsWith('/planned-transactions/planned-overdue/cancel')) {
      state.changed = true
      return Response.json({ ...overdue, status: 'Cancelled', isCancelled: true })
    }
    if (method === 'POST' && url.endsWith('/transactions/tx-linked/cancel')) {
      state.changed = true
      state.linkedCancelled = true
      return Response.json({ ...linked, isCancelled: true })
    }
    if (method === 'POST' && url.endsWith('/transactions/tx-standalone/cancel')) {
      state.changed = true
      return Response.json({ ...standalone, isCancelled: true })
    }
    throw new Error(`URL inesperada: ${method} ${url}`)
  }))
  return { calls, state }
}

function callsFor(calls: Call[], fragment: string): Call[] {
  return calls.filter((call) => call.url.includes(fragment))
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
  vi.setSystemTime(new Date('2026-12-15T15:00:00Z'))
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('FinancialCalendarDetails', () => {
  describe('valor real por competência (PROJ-04)', () => {
    const recurrenceItem = (overrides: Partial<FinancialCalendarItem> = {}): FinancialCalendarItem => ({
      ...calendarItem(overdue),
      id: 'obligation-nov',
      source: 'RecurrenceOccurrence',
      status: 'Pending',
      amount: '750.00',
      date: '2026-12-06',
      scheduledDate: '2026-12-06',
      description: 'Crediário Solar',
      recurrenceId: 'rec-1',
      occurrenceNumber: 3,
      reconciliationStatus: 'Planned',
      baseAmount: '750.00',
      amountSource: 'Base',
      allowedActions: [],
      ...overrides,
    })

    it('mostra projetado, real confirmado, diferença e pendente de pagamento (confirmar não é pagar)', () => {
      mockApi()
      render(<FinancialCalendarDetails workspaceId="family-1" item={recurrenceItem({ amount: '748.31', amountSource: 'Confirmed' })} returnFocus={null} onClose={vi.fn()} onChanged={vi.fn()} />)
      expect(screen.getByText('Projetado (valor-base)').nextSibling?.textContent).toContain('750,00')
      expect(screen.getByText('Real confirmado').nextSibling?.textContent).toContain('748,31')
      expect(screen.getByText('Diferença para o projetado').nextSibling?.textContent).toContain('1,69')
      expect(screen.getByText('Pagamento').nextSibling?.textContent).toBe('Pendente de pagamento')
      expect(screen.getByRole('button', { name: 'Corrigir valor real' })).toBeTruthy()
    })

    it('uma competência paga mostra Pago e não oferece nova confirmação', () => {
      mockApi()
      render(<FinancialCalendarDetails workspaceId="family-1" item={recurrenceItem({ reconciliationStatus: 'Reconciled', status: 'Realized' })} returnFocus={null} onClose={vi.fn()} onChanged={vi.fn()} />)
      expect(screen.getByText('Pagamento').nextSibling?.textContent).toBe('Pago')
      expect(screen.queryByRole('button', { name: /valor real/ })).toBeNull()
    })

    it('valor vindo do banco mostra a origem e não oferece confirmação manual nem novo vínculo', () => {
      mockApi()
      render(<FinancialCalendarDetails workspaceId="family-1" item={recurrenceItem({ amount: '748.31', amountSource: 'Confirmed', confirmationSource: 'PluggyAuto' })} returnFocus={null} onClose={vi.fn()} onChanged={vi.fn()} />)
      expect(screen.getByText('Origem do valor').nextSibling?.textContent).toBe('Banco (automático)')
      expect(screen.getByText('Pagamento').nextSibling?.textContent).toBe('Pendente de pagamento')
      expect(screen.queryByRole('button', { name: /valor real/ })).toBeNull()
      expect(screen.queryByRole('button', { name: 'Vincular agendamento do banco' })).toBeNull()
    })

    it('sem fonte bancária segura permite vincular a um débito do banco, aplicando o valor sem segunda confirmação', async () => {
      const { calls } = mockApi()
      const onChanged = vi.fn()
      calls.length = 0
      vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        calls.push({ url: String(input), init })
        if (String(input).includes('/csrf')) return Response.json({ token: 't' })
        if (String(input).includes('/bank-candidates')) return Response.json([{ transactionId: 'tx-1', date: '2026-12-06', amount: '748.31', description: 'SAIDA CREDIARIO AUTOM', status: 'Pending' }])
        return Response.json({ recurrenceId: 'rec-1', competence: '2026-12', plannedTransactionId: 'p', dueDate: '2026-12-06', baseAmount: '750.00', adjustedAmount: '750.00', confirmedAmount: '748.31', confirmedAt: '2026-12-15T15:00:00Z', created: true, source: 'ManualLink' })
      }))
      render(<FinancialCalendarDetails workspaceId="family-1" item={recurrenceItem()} returnFocus={null} onClose={vi.fn()} onChanged={onChanged} />)

      fireEvent.click(screen.getByRole('button', { name: 'Vincular agendamento do banco' }))
      const panel = await screen.findByRole('region', { name: 'Vincular agendamento do banco' })
      expect(await within(panel).findByText(/SAIDA CREDIARIO AUTOM/)).toBeTruthy()
      fireEvent.click(within(panel).getByRole('button', { name: 'Vincular' }))

      await waitFor(() => expect(onChanged).toHaveBeenCalled())
      const post = callsFor(calls, '/recurrences/rec-1/competences/2026-12/bank-link')[0]
      expect(post.init?.method).toBe('POST')
      expect(JSON.parse(String(post.init?.body))).toEqual({ transactionId: 'tx-1' })
    })
    describe('competência fechada "a revisar"', () => {
      const review = (overrides: Partial<FinancialCalendarItem> = {}) => recurrenceItem({
        description: 'PRONAMPE', amount: '1900.00', baseAmount: '1900.00', date: '2025-11-10', scheduledDate: '2025-11-10', status: 'NeedsReview', reconciliationStatus: 'NeedsReview', ...overrides,
      })
      const stubFetch = (calls: Call[]) => vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        calls.push({ url: String(input), init })
        if (String(input).includes('/csrf')) return Response.json({ token: 't' })
        if (String(input).includes('/review-candidates')) return Response.json([{ transactionId: 'tx-pago', date: '2025-11-23', amount: '1906.44', description: 'Pagamento efetuado|ITAUBANCO', accountName: 'Nubank PJ' }])
        return new Response(null, { status: 204 })
      }))

      it('marca como paga pela movimentação escolhida, sem criar despesa, e recarrega a agenda', async () => {
        const calls: Call[] = []
        stubFetch(calls)
        const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
        const onChanged = vi.fn()
        render(<FinancialCalendarDetails workspaceId="family-1" item={review()} returnFocus={null} onClose={vi.fn()} onChanged={onChanged} />)
        expect(screen.queryByRole('button', { name: /valor real/ })).toBeNull()

        fireEvent.click(screen.getByRole('button', { name: 'Marcar como paga' }))
        const panel = await screen.findByRole('region', { name: 'Marcar como paga por uma movimentação' })
        expect(await within(panel).findByText(/Pagamento efetuado\|ITAUBANCO/)).toBeTruthy()
        fireEvent.click(within(panel).getByRole('button', { name: 'Foi este' }))

        await waitFor(() => expect(onChanged).toHaveBeenCalled())
        expect(confirm.mock.calls[0][0]).toContain('Nenhuma despesa nova é criada')
        const post = callsFor(calls, '/recurrences/rec-1/competences/2025-11/settle')[0]
        expect(post.init?.method).toBe('POST')
        expect(JSON.parse(String(post.init?.body))).toEqual({ transactionId: 'tx-pago' })
        confirm.mockRestore()
      })

      it('o lançamento que pagou uma competência fechada permite desfazer o pagamento; no mês corrente, não', async () => {
        const calls: Call[] = []
        stubFetch(calls)
        const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
        const onChanged = vi.fn()
        const now = new Date()
        const thisMonth = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}`
        // Quitada, a competência aparece na Agenda como o lançamento do banco (sem recorrência), com a recorrência e a competência que ele quita.
        const paid = (competence: string): FinancialCalendarItem => ({
          ...calendarItem(overdue), id: 'tx-pago', source: 'Transaction', status: 'Realized', origin: 'PluggyImport', amount: '1906.44', date: `${competence}-23`,
          description: 'Pagamento efetuado|ITAUBANCO', recurrenceId: null, occurrenceNumber: null, scheduledDate: null, allowedActions: [], reconciliationStatus: 'Reconciled',
          settledRecurrenceId: 'rec-1', settledCompetence: competence,
        })
        const { unmount } = render(<FinancialCalendarDetails workspaceId="family-1" item={paid(thisMonth)} returnFocus={null} onClose={vi.fn()} onChanged={vi.fn()} />)
        expect(screen.queryByRole('button', { name: 'Desfazer pagamento' })).toBeNull()
        unmount()

        render(<FinancialCalendarDetails workspaceId="family-1" item={paid('2025-11')} returnFocus={null} onClose={vi.fn()} onChanged={onChanged} />)
        expect(screen.queryByRole('button', { name: 'Marcar como paga' })).toBeNull()
        fireEvent.click(screen.getByRole('button', { name: 'Desfazer pagamento' }))

        await waitFor(() => expect(onChanged).toHaveBeenCalled())
        expect(confirm.mock.calls[0][0]).toContain('volta a ficar "a revisar"')
        expect(callsFor(calls, '/recurrences/rec-1/competences/2025-11/unsettle')[0].init?.method).toBe('POST')
        confirm.mockRestore()
      })
    })

    it('confirma o valor somente da competência, envia o decimal exato e recarrega a agenda', async () => {
      const { calls } = mockApi()
      const onChanged = vi.fn()
      calls.length = 0
      vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        calls.push({ url: String(input), init })
        if (String(input).includes('/csrf')) return Response.json({ token: 't' })
        return Response.json({ recurrenceId: 'rec-1', competence: '2026-12', plannedTransactionId: 'p', dueDate: '2026-12-06', baseAmount: '750.00', adjustedAmount: '750.00', confirmedAmount: '748.31', confirmedAt: '2026-12-15T15:00:00Z', created: true })
      }))
      render(<FinancialCalendarDetails workspaceId="family-1" item={recurrenceItem()} returnFocus={null} onClose={vi.fn()} onChanged={onChanged} />)

      fireEvent.click(screen.getByRole('button', { name: 'Confirmar valor real' }))
      const form = screen.getByRole('form', { name: 'Confirmar valor real da competência' })
      expect(within(form).getByText(/somente para 12\/2026/)).toBeTruthy()
      fireEvent.change(within(form).getByLabelText('Valor real confirmado'), { target: { value: '748,31' } })
      fireEvent.click(within(form).getByRole('button', { name: 'Confirmar valor' }))

      await waitFor(() => expect(onChanged).toHaveBeenCalled())
      const put = callsFor(calls, '/recurrences/rec-1/competences/2026-12/confirmed-amount')[0]
      expect(put.init?.method).toBe('PUT')
      expect(JSON.parse(String(put.init?.body))).toEqual({ amount: '748.31' })
    })
  })

  it('parcela de dívida sem conta é consultiva, nunca consultada como lançamento', async () => {
    const { calls } = mockApi()
    render(<FinancialCalendarDetails workspaceId="family-1" item={{ ...calendarItem(overdue), source: 'DebtInstallment', account: null, allowedActions: [] }} returnFocus={null} onClose={vi.fn()} onChanged={vi.fn()} />)
    expect(screen.getByText('Sem conta atribuída')).toBeTruthy()
    expect(screen.getByText(/consulte e altere pelo fluxo de Dívidas/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Realizar' })).toBeNull()
    expect(calls).toHaveLength(0)
  })

  it('não inventa ações quando o backend devolve lista vazia', async () => {
    const { state } = mockApi()
    state.noActions = true
    render(<FinancialCalendarPage workspaceId="family-1" />)
    fireEvent.click(await screen.findByRole('button', { name: 'Ver detalhes de Salário recebido' }))
    const dialog = await screen.findByRole('dialog')
    await waitFor(() => expect(within(dialog).queryByRole('status')).toBeNull())
    expect(within(dialog).queryByRole('button', { name: 'Editar' })).toBeNull()
    expect(within(dialog).queryByRole('button', { name: 'Cancelar lançamento' })).toBeNull()
  })

  it('estado cancelado consultado no detalhe prevalece sobre Pending da agenda antiga', async () => {
    const { state } = mockApi()
    state.cancelledDetail = true
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')
    fireEvent.click(screen.getByRole('gridcell', { name: /10\/12\/2026/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Conta vencida' }))
    const dialog = await screen.findByRole('dialog')
    expect(await within(dialog).findByText('Cancelado')).toBeTruthy()
    expect(within(dialog).queryByRole('button', { name: 'Realizar' })).toBeNull()
    expect(within(dialog).queryByRole('button', { name: 'Cancelar previsão' })).toBeNull()
  })

  it('preserva detalhe e valores após conflito, sem anunciar sucesso nem recalcular saldos', async () => {
    const { state, calls } = mockApi()
    state.conflict = true
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')
    fireEvent.click(screen.getByRole('gridcell', { name: /10\/12\/2026/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Conta vencida' }))
    const dialog = await screen.findByRole('dialog')
    const cancel = await within(dialog).findByRole('button', { name: 'Cancelar previsão' })
    const before = callsFor(calls, '/financial-calendar?').length
    fireEvent.click(cancel)
    expect(await within(dialog).findByRole('alert')).toHaveProperty('textContent', 'Previsão já realizada em outra sessão.')
    expect(callsFor(calls, '/financial-calendar?')).toHaveLength(before)
    expect(within(dialog).getByText('Conta vencida')).toBeTruthy()
  })

  it('consulta previsão de origem sem mutação e distingue data/valor previstos dos efetivos', async () => {
    const { calls } = mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    fireEvent.click(await screen.findByRole('button', { name: 'Ver detalhes de Aluguel realizado' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(await within(dialog).findByRole('button', { name: 'Ver previsão de origem' }))
    expect(await within(dialog).findByRole('region', { name: 'Previsão de origem' })).toHaveProperty('textContent', expect.stringContaining('10/12/2026'))
    expect(calls.some(call => call.init?.method === 'POST')).toBe(false)
    expect(within(dialog).getByText('Data efetiva')).toBeTruthy()
  })

  it('abre, exibe as propriedades disponíveis, gerencia foco e fecha por teclado', async () => {
    mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')
    fireEvent.click(screen.getByRole('gridcell', { name: /20\/12\/2026/ }))
    const trigger = screen.getByRole('button', { name: 'Ver detalhes de Aluguel previsto' })

    fireEvent.click(trigger)

    const dialog = await screen.findByRole('dialog', { name: 'Detalhes do compromisso' })
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Fechar detalhes' }))
    expect(within(dialog).getByText(/1\.234,56/)).toBeTruthy()
    expect(within(dialog).getByText('Despesa')).toBeTruthy()
    expect(within(dialog).getByText('20/12/2026')).toBeTruthy()
    expect(within(dialog).getByText('Conta histórica (inativa)')).toBeTruthy()
    expect(within(dialog).getByText('Categoria antiga (inativa)')).toBeTruthy()
    expect(within(dialog).getAllByText('Previsão')).toHaveLength(2)
    expect(within(dialog).getByText('Pendente')).toBeTruthy()
    await within(dialog).findByRole('button', { name: 'Cancelar previsão' })

    fireEvent.keyDown(dialog, { key: 'Tab', shiftKey: true })
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'Cancelar previsão' }))
    fireEvent.keyDown(dialog, { key: 'Escape' })

    expect(screen.queryByRole('dialog')).toBeNull()
    expect(document.activeElement).toBe(trigger)
  })

  it('oferece ações conforme origem e impede editar uma realização vinculada', async () => {
    mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')

    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Salário recebido' }))
    let dialog = await screen.findByRole('dialog')
    expect(await within(dialog).findByRole('button', { name: 'Editar' })).toBeTruthy()
    expect(within(dialog).getByRole('button', { name: 'Cancelar lançamento' })).toBeTruthy()
    expect(within(dialog).queryByRole('button', { name: 'Realizar' })).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Fechar detalhes' }))

    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Aluguel realizado' }))
    dialog = await screen.findByRole('dialog')
    expect(await within(dialog).findByText(/Cancelá-lo fará a previsão voltar a ficar pendente/)).toBeTruthy()
    expect(within(dialog).queryByRole('button', { name: 'Editar' })).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Fechar detalhes' }))

    fireEvent.click(screen.getByRole('gridcell', { name: /10\/12\/2026/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Conta vencida' }))
    dialog = await screen.findByRole('dialog')
    expect(await within(dialog).findByRole('button', { name: 'Realizar' })).toBeTruthy()
    expect(within(dialog).getByRole('button', { name: 'Editar' })).toBeTruthy()
    expect(within(dialog).getByRole('button', { name: 'Cancelar previsão' })).toBeTruthy()
  })

  it('realiza com valor efetivo diferente, recarrega agenda/resumo/evolução e preserva o contexto', async () => {
    const { calls } = mockApi()
    const changed = vi.fn()
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<FinancialCalendarPage workspaceId="family-1" onChanged={changed} />)
    await screen.findByText('Salário recebido')
    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: inactiveAccount.id } })
    fireEvent.change(screen.getByLabelText('Tipo'), { target: { value: 'Expense' } })
    await waitFor(() => expect(callsFor(calls, '/financial-calendar?').length).toBeGreaterThanOrEqual(3))
    fireEvent.click(screen.getByRole('gridcell', { name: /20\/12\/2026/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Aluguel previsto' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(await within(dialog).findByRole('button', { name: 'Realizar' }))
    fireEvent.change(within(dialog).getByLabelText('Valor efetivo (R$)'), { target: { value: '999,99' } })
    const calendarBefore = callsFor(calls, '/financial-calendar?').length
    const balancesBefore = callsFor(calls, '/financial-calendar/balances?').length

    fireEvent.click(within(dialog).getByRole('button', { name: 'Realizar' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const realization = calls.find((call) => call.url.endsWith('/planned-transactions/planned-pending/realize'))!
    expect(realization.init?.headers).toMatchObject({ 'X-CSRF-TOKEN': 'csrf-token' })
    expect(JSON.parse(String(realization.init?.body))).toEqual({ amount: '999.99', transactionDate: '2026-12-15' })
    expect(window.confirm).toHaveBeenCalledWith(expect.stringContaining('R$ 999,99'))
    await waitFor(() => expect(callsFor(calls, '/financial-calendar?').length).toBeGreaterThan(calendarBefore))
    await waitFor(() => expect(callsFor(calls, '/financial-calendar/balances?').length).toBeGreaterThan(balancesBefore))
    expect(changed).toHaveBeenCalledTimes(1)
    expect((screen.getByLabelText('Conta') as HTMLSelectElement).value).toBe(inactiveAccount.id)
    expect((screen.getByLabelText('Tipo') as HTMLSelectElement).value).toBe('Expense')
    expect(screen.getByRole('gridcell', { name: /20\/12\/2026/ }).getAttribute('aria-pressed')).toBe('true')
    expect(await within(screen.getByText('Saiu da conta em despesas').parentElement!).findByText(/R\$\s999,99/)).toBeTruthy()
    expect(await within(screen.getByText('Saldo no início do período').parentElement!).findByText(/R\$\s777,77/)).toBeTruthy()
  })

  it('reutiliza a edição de previsão e mantém conta e categoria históricas selecionáveis', async () => {
    const { calls } = mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')
    fireEvent.click(screen.getByRole('gridcell', { name: /20\/12\/2026/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Aluguel previsto' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(await within(dialog).findByRole('button', { name: 'Editar' }))

    expect(await within(dialog).findByRole('heading', { name: 'Editar previsão' })).toBeTruthy()
    expect((within(dialog).getByLabelText('Conta') as HTMLSelectElement).value).toBe(inactiveAccount.id)
    expect((within(dialog).getByLabelText('Categoria') as HTMLInputElement).value).toBe(`${inactiveCategory.name} — inativa`)
    fireEvent.change(within(dialog).getByLabelText('Descrição'), { target: { value: 'Aluguel corrigido' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Salvar' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const update = calls.find((call) => call.url.endsWith('/planned-transactions/planned-pending') && call.init?.method === 'PUT')!
    expect(JSON.parse(String(update.init?.body))).toMatchObject({
      description: 'Aluguel corrigido',
      amount: '1234.56',
      accountId: inactiveAccount.id,
      categoryId: inactiveCategory.id,
    })
  })

  it('confirma cancelamentos com valor e consequência, inclusive a reabertura da previsão', async () => {
    const { calls } = mockApi()
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValue(true)
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')
    fireEvent.click(screen.getByRole('gridcell', { name: /10\/12\/2026/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Conta vencida' }))
    let dialog = await screen.findByRole('dialog')
    const cancelPlannedButton = await within(dialog).findByRole('button', { name: 'Cancelar previsão' })

    fireEvent.click(cancelPlannedButton)
    expect(calls.some((call) => call.url.endsWith('/planned-overdue/cancel'))).toBe(false)
    expect(confirm.mock.calls[0][0]).toMatch(/Conta vencida.*R\$ 10,05.*deixará de participar da projeção/)
    fireEvent.click(cancelPlannedButton)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    fireEvent.click(await screen.findByRole('gridcell', { name: /15\/12\/2026/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Aluguel realizado' }))
    dialog = await screen.findByRole('dialog')
    fireEvent.click(await within(dialog).findByRole('button', { name: 'Desfazer realização' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(confirm.mock.calls.at(-1)?.[0]).toMatch(/Aluguel realizado.*R\$ 800,00.*voltará a ficar pendente/)
    // Depois da ação a agenda recarrega e a lista do dia sai da tela por um instante: procura a região e o item juntos até aparecerem.
    const reopened = (await waitFor(() => within(screen.getByRole('region', { name: 'Compromissos de 15/12/2026' })).getByText('Aluguel reaberto'))).closest('li')!
    expect(within(reopened).getByText('Pendente')).toBeTruthy()
  })

  it('preserva o painel e os dados anteriores quando uma ação falha', async () => {
    const { state } = mockApi()
    state.failNextAction = true
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')
    fireEvent.click(screen.getByRole('gridcell', { name: /10\/12\/2026/ }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver detalhes de Conta vencida' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(await within(dialog).findByRole('button', { name: 'Cancelar previsão' }))

    expect(await within(dialog).findByRole('alert')).toHaveProperty('textContent', 'Falha ao salvar a previsão (HTTP 503).')
    expect(within(dialog).getByText('Conta vencida')).toBeTruthy()
    expect(screen.getByText('Entrou na conta em receitas')).toBeTruthy()
    expect(screen.getByRole('grid')).toBeTruthy()
  })
})
