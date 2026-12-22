import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import type { FinancialAccount } from '../api/accounts'
import type {
  FinancialCalendarBalanceResponse,
  FinancialCalendarItem,
  FinancialCalendarMonthlyProjectionResponse,
  FinancialCalendarResponse,
} from '../api/financialCalendar'
import { bankScheduleLabel } from '../api/financialCalendar'
import { addCalendarMonths } from '../dates'
import { PersonalFinance } from './PersonalFinance'
import { preloadScreens } from './screens'
import { FinancialCalendarPage } from './FinancialCalendar'

// Cada tela é um arquivo à parte: já baixadas, trocam na hora, como no site depois da abertura. O primeiro carregamento é testado em screenLoading.test.tsx.
beforeAll(preloadScreens, 60_000)

type Call = { url: string; init?: RequestInit }

const account = (id: string, name: string, isActive = true): FinancialAccount => ({
  id,
  name,
  institution: null,
  type: 'Checking',
  financialScope: 'PF',
  responsible: null,
  openingBalance: null,
  openingBalanceDate: null,
  isActive,
  currency: 'BRL',
  createdAt: '2026-01-01T00:00:00Z',
})

const itau = account('acc-itau', 'Itaú PF')
const nubank = account('acc-nubank', 'Nubank', false)

const item = (overrides: Partial<FinancialCalendarItem> = {}): FinancialCalendarItem => ({
  id: 'tx-income',
  source: 'Transaction',
  status: 'Realized',
  type: 'Income',
  amount: '9999999999999.99',
  date: '2026-12-15',
  description: 'Salário recebido',
  account: { id: itau.id, name: itau.name, isActive: true },
  category: { id: 'cat-income', name: 'Salário', isActive: true },
  currency: 'BRL',
  plannedTransactionId: null,
  ...overrides,
})

const items: FinancialCalendarItem[] = [
  item(),
  item({
    id: 'planned-overdue',
    source: 'PlannedTransaction',
    status: 'Overdue',
    type: 'Expense',
    amount: '10.05',
    date: '2026-12-10',
    description: 'Conta vencida',
    category: { id: 'cat-bills', name: 'Contas', isActive: true },
  }),
  item({
    id: 'planned-pending',
    source: 'PlannedTransaction',
    status: 'Pending',
    type: 'Expense',
    amount: '1234.56',
    date: '2026-12-20',
    description: 'Aluguel previsto',
    account: { id: nubank.id, name: nubank.name, isActive: false },
    category: null,
  }),
]

const summary = {
  realizedIncome: '9999999999999.99',
  realizedExpense: '200.00',
  pendingIncome: '500.00',
  pendingExpense: '1234.56',
  overdueIncome: '0.00',
  overdueExpense: '10.05',
}

function response(overrides: Partial<FinancialCalendarResponse> = {}): FinancialCalendarResponse {
  return {
    from: '2026-12-01',
    through: '2026-12-31',
    summary,
    items,
    ...overrides,
  }
}

function balanceResponse(overrides: Partial<FinancialCalendarBalanceResponse> = {}): FinancialCalendarBalanceResponse {
  return {
    from: '2026-12-01',
    through: '2026-12-31',
    accountId: null,
    openingBalance: '900.00',
    unavailableReason: null,
    days: [
      {
        date: '2026-12-14',
        kind: 'Realized',
        income: '100.00',
        expense: '0.00',
        transferIn: '0.00',
        transferOut: '0.00',
        closingBalance: '1000.00',
        hasOverduePending: false,
        isNegative: false,
        chartPosition: 0,
        unavailableReason: null,
      },
      {
        date: '2026-12-15',
        kind: 'Projected',
        income: '0.00',
        expense: '1050.00',
        transferIn: '0.00',
        transferOut: '0.00',
        closingBalance: '-50.00',
        hasOverduePending: true,
        isNegative: true,
        chartPosition: 1000,
        unavailableReason: null,
      },
      {
        date: '2026-12-20',
        kind: 'Projected',
        income: '550.00',
        expense: '0.00',
        transferIn: '0.00',
        transferOut: '0.00',
        closingBalance: '500.00',
        hasOverduePending: true,
        isNegative: false,
        chartPosition: 476,
        unavailableReason: null,
      },
    ],
    risk: {
      minimumProjectedBalance: '-50.00',
      firstNegativeProjectedDate: '2026-12-15',
      endingProjectedBalance: '500.00',
    },
    ...overrides,
  }
}

function mockApi(
  calendar: (url: string) => Response | Promise<Response> = () => Response.json(response()),
  balances: (url: string) => Response | Promise<Response> = () => Response.json(balanceResponse()),
  monthly: (url: string) => Response | Promise<Response> = () => Response.json(monthlyResponse()),
  accounts: FinancialAccount[] = [itau, nubank],
) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      calls.push({ url, init })
      if (/\/accounts(?:\?|$)/.test(url)) return Response.json(accounts)
      if (url.includes('/credit-cards/invoice-overview')) return Response.json({ competence: '2026-12', today: '2026-12-10', cards: [], obligation: '0.00', paid: '0.00', remaining: '0.00', coverage: { complete: true, reasons: [] } })
      if (url.includes('/financial-planning/six-months?')) return monthly(url)
      if (url.includes('/financial-calendar/balances?')) return balances(url)
      if (url.includes('/financial-calendar?')) return calendar(url)
      throw new Error(`URL inesperada: ${url}`)
    }),
  )
  return calls
}

function monthlyResponse(): FinancialCalendarMonthlyProjectionResponse {
  return {
    from: '2026-12',
    months: Array.from({ length: 6 }, (_, index) => {
      const month = addCalendarMonths('2026-12-01', index).slice(0, 7)
      return {
        month,
        realizedIncome: '0.00', realizedExpense: '0.00', pendingIncome: '0.00', pendingExpense: '0.00',
        overdueIncome: '0.00', overdueExpense: '0.00', openingBalance: '100.00', closingBalance: '100.00',
        minimumProjectedBalance: '100.00', firstNegativeProjectedDate: null, unavailableReason: null,
      }
    }),
  }
}

function calendarCalls(calls: Call[]): Call[] {
  return calls.filter((call) => call.url.includes('/financial-calendar?'))
}

function balanceCalls(calls: Call[]): Call[] {
  return calls.filter((call) => call.url.includes('/financial-calendar/balances?'))
}

function monthlyCalls(calls: Call[]): Call[] {
  return calls.filter((call) => call.url.includes('/financial-planning/six-months?'))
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

describe('FinancialCalendarPage — mês, calendário e compromissos', () => {
  it('abre no mês atual de São Paulo, consulta o intervalo correto e destaca hoje', async () => {
    const calls = mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)

    expect(await screen.findByText('Dezembro de 2026')).toBeTruthy()
    await waitFor(() => expect(calendarCalls(calls)).toHaveLength(1))
    const query = new URL(calendarCalls(calls)[0].url, 'http://x').searchParams
    expect(Object.fromEntries(query)).toEqual({ from: '2026-12-01', through: '2026-12-31', includeTransfers: 'true' })
    const today = screen.getByRole('gridcell', { name: /15\/12\/2026/ })
    expect(today.getAttribute('aria-current')).toBe('date')
    expect(today.getAttribute('aria-pressed')).toBe('true')
  })

  it('mostra resumo vindo da API sem perder precisão e itens realizados, pendentes e vencidos', async () => {
    mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)

    const monthlySummary = await screen.findByLabelText('Resumo financeiro do mês')
    expect(within(monthlySummary).getByText(/↑ R\$\s9\.999\.999\.999\.999,99/)).toBeTruthy()
    expect(within(monthlySummary).getByText('Sem valor neste mês: receitas vencidas.')).toBeTruthy()
    expect(within(screen.getByText('Despesas vencidas').parentElement!).getByText(/↓ R\$\s10,05/)).toBeTruthy()

    let events = screen.getByLabelText(/Compromissos de 15\/12\/2026/)
    expect(within(events).getByText('Salário recebido')).toBeTruthy()
    expect(within(events).getByText('Realizado')).toBeTruthy()

    fireEvent.click(screen.getByRole('gridcell', { name: /20\/12\/2026/ }))
    events = screen.getByLabelText(/Compromissos de 20\/12\/2026/)
    expect(within(events).getByText('Aluguel previsto')).toBeTruthy()
    expect(within(events).getByText('Pendente')).toBeTruthy()
    expect(events.textContent).toMatch(/−R\$\s1\.234,56/)
    expect(events.textContent).toContain('Nubank (inativa)')
    expect(within(events).getByRole('button', { name: 'Ver detalhes de Aluguel previsto' })).toBeTruthy()

    fireEvent.click(screen.getByRole('gridcell', { name: /10\/12\/2026/ }))
    expect(within(screen.getByLabelText(/Compromissos de 10\/12\/2026/)).getByText('Vencido')).toBeTruthy()
  })

  it('despesa vencida com débito já agendado no banco aparece como agendada para a data do banco, não como vencida', async () => {
    const vivo = item({ id: 'vivo', source: 'PlannedTransaction', status: 'Pending', type: 'Expense', amount: '361.00', date: '2026-12-10', description: 'Vivo', bankScheduledDate: '2026-12-17' })
    mockApi(() => Response.json(response({ items: [vivo] })))
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByLabelText('Resumo financeiro do mês')

    fireEvent.click(screen.getByRole('gridcell', { name: /10\/12\/2026/ }))
    const events = screen.getByLabelText(/Compromissos de 10\/12\/2026/)
    expect(await within(events).findByText('Agendado no banco para 17/12/2026')).toBeTruthy()
    expect(within(events).getByText('Vivo')).toBeTruthy()
    expect(within(events).queryByText('Vencido')).toBeNull()
  })

  it('o rótulo diz "agendado" para data futura e "em processamento" quando a data do banco já passou', () => {
    expect(bankScheduleLabel({ bankScheduledDate: '2026-12-17' }, '2026-12-11')).toBe('Agendado no banco para 17/12/2026')
    expect(bankScheduleLabel({ bankScheduledDate: '2026-12-11' }, '2026-12-11')).toBe('Agendado no banco para 11/12/2026')
    expect(bankScheduleLabel({ bankScheduledDate: '2026-12-10' }, '2026-12-11')).toBe('Em processamento no banco desde 10/12/2026')
    expect(bankScheduleLabel({ bankScheduledDate: null }, '2026-12-11')).toBeNull()
  })

  it('permite selecionar dia vazio e anuncia ausência de acontecimentos', async () => {
    mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')

    fireEvent.click(screen.getByRole('gridcell', { name: /16\/12\/2026: sem acontecimentos/ }))

    expect(screen.getByText('Compromissos de 16/12/2026')).toBeTruthy()
    expect(screen.getByText('Nenhum acontecimento nesta data.')).toBeTruthy()
  })

  it('mês sem acontecimentos: os seis totais zerados viram uma linha só', async () => {
    const zeroSummary = {
      realizedIncome: '0.00',
      realizedExpense: '0.00',
      pendingIncome: '0.00',
      pendingExpense: '0.00',
      overdueIncome: '0.00',
      overdueExpense: '0.00',
    }
    mockApi(() => Response.json(response({ summary: zeroSummary, items: [] })))
    render(<FinancialCalendarPage workspaceId="family-1" />)

    const monthlySummary = await screen.findByLabelText('Resumo financeiro do mês')
    expect(within(monthlySummary).queryByText(/R\$/)).toBeNull()
    expect(within(monthlySummary).getByText('Sem valor neste mês: entrou na conta em receitas, saiu da conta em despesas, receitas pendentes, despesas pendentes, receitas vencidas, despesas vencidas.')).toBeTruthy()
    expect(screen.getByText('Nenhum acontecimento nesta data.')).toBeTruthy()
  })

  it('exibe os totais de entradas e saídas do servidor sem recalcular, com os componentes separados', async () => {
    const summary = {
      realizedIncome: '100.00',
      realizedExpense: '40.00',
      pendingIncome: '0.00',
      pendingExpense: '0.00',
      overdueIncome: '0.00',
      overdueExpense: '0.00',
      transfersReceived: '12692.00',
      transfersSent: '0.00',
      totalInflows: '12792.00',
      totalOutflows: '40.00',
    }
    mockApi(() => Response.json(response({ summary, items: [] })))
    render(<FinancialCalendarPage workspaceId="family-1" />)

    const monthlySummary = await screen.findByLabelText('Resumo financeiro do mês')
    expect(within(monthlySummary).getByText(/Total que entrou na conta/).parentElement?.textContent).toMatch(/R\$\s12\.792,00/)
    // Sem devolução nem transferência enviada, o total de saídas seria o mesmo número das despesas: aparece uma vez só.
    expect(within(monthlySummary).queryByText(/Total que saiu da conta/)).toBeNull()
    expect(within(monthlySummary).getByText('Saiu da conta em despesas').parentElement?.textContent).toMatch(/R\$\s40,00/)
    expect(within(monthlySummary).getByText(/Transferências recebidas/).parentElement?.textContent).toMatch(/R\$\s12\.692,00/)
    expect(within(monthlySummary).getByText('Entrou na conta em receitas').parentElement?.textContent).toMatch(/R\$\s100,00/)
  })
})

describe('FinancialCalendarPage — próximos compromissos', () => {
  const upcoming = () => screen.findByRole('region', { name: 'Próximos compromissos' })

  it('abre com o que vence primeiro, antes do calendário; vencidos ficam numa linha própria e realizados não entram', async () => {
    mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)

    const region = await upcoming()
    expect(region.compareDocumentPosition(screen.getByRole('grid')) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(within(region).getByText('1 vencido neste mês')).toBeTruthy()
    const rows = within(region).getAllByRole('listitem').map((row) => row.textContent)
    expect(rows.at(-1)).toMatch(/^Aluguel previsto−R\$\s1\.234,56Domingo, 20\/12 · Nubank$/)
    expect(within(region).queryByText('Salário recebido')).toBeNull()

    fireEvent.click(within(region).getByRole('button', { name: 'Aluguel previsto' }))
    expect(await screen.findByRole('dialog', { name: 'Detalhes do compromisso' })).toBeTruthy()
  })

  it('ordena por data e mostra o restante só a pedido', async () => {
    const many = [22, 19, 30, 18, 25, 21, 28].map((day) => item({ id: `p${day}`, source: 'PlannedTransaction', status: 'Pending', type: 'Expense', date: `2026-12-${day}`, description: `Conta ${day}` }))
    mockApi(() => Response.json(response({ items: many })))
    render(<FinancialCalendarPage workspaceId="family-1" />)

    const region = await upcoming()
    const names = () => within(region).getAllByRole('button', { name: /^Conta/ }).map((button) => button.textContent)
    expect(names()).toEqual(['Conta 18', 'Conta 19', 'Conta 21', 'Conta 22', 'Conta 25'])
    fireEvent.click(within(region).getByRole('button', { name: 'Ver mais 2' }))
    expect(names()).toHaveLength(7)
  })

  it('sem nada mais em aberto no mês atual, mostra o próximo compromisso do mês seguinte', async () => {
    const calls = mockApi((url) => Response.json(response({
      items: url.includes('from=2027-01-01') ? [item({ id: 'jan', source: 'PlannedTransaction', status: 'Pending', type: 'Expense', date: '2027-01-05', description: 'Condomínio' })] : [item()],
    })))
    render(<FinancialCalendarPage workspaceId="family-1" />)

    expect(await screen.findByRole('button', { name: 'Condomínio' })).toBeTruthy()
    expect(screen.getByText('Nada mais em aberto em dezembro de 2026. Do próximo mês:')).toBeTruthy()
    expect(calendarCalls(calls)).toHaveLength(2)
    // O calendário continua no mês atual; só a lista olhou adiante.
    expect(screen.getByRole('region', { name: 'Calendário de Dezembro de 2026' })).toBeTruthy()
  })

  it('falha ao olhar o mês seguinte é dita, sem afirmar que não há compromisso', async () => {
    mockApi((url) => url.includes('from=2027-01-01') ? new Response(null, { status: 503 }) : Response.json(response({ items: [] })))
    render(<FinancialCalendarPage workspaceId="family-1" />)
    expect(await screen.findByText(/Não foi possível consultar o próximo mês/)).toBeTruthy()
  })

  it('no celular, os blocos de conferência ficam recolhidos e só consultam ao abrir', async () => {
    vi.stubGlobal('matchMedia', (query: string) => ({ matches: query === '(max-width: 40rem)', media: query, addEventListener: () => {}, removeEventListener: () => {} }))
    const calls = mockApi()
    const rendered = render(<FinancialCalendarPage workspaceId="family-1" />)
    await upcoming()
    expect([...rendered.container.querySelectorAll('.calendar-section > summary')].map((summary) => summary.textContent)).toEqual(['Faturas de cartão do mês', 'Totais do mês', 'Situação do orçamento', 'Evolução do saldo'])
    expect(calls.some((call) => call.url.includes('/invoice-overview'))).toBe(false)
    expect(screen.queryByLabelText('Resumo financeiro do mês')).toBeNull()

    const totals = screen.getByText('Totais do mês').parentElement as HTMLDetailsElement
    totals.open = true
    fireEvent(totals, new Event('toggle'))
    expect(await screen.findByLabelText('Resumo financeiro do mês')).toBeTruthy()
  })
})

describe('FinancialCalendarPage — navegação e filtros', () => {
  it('navega entre meses atravessando o ano e retorna ao mês atual', async () => {
    const calls = mockApi((url) => {
      const query = new URL(url, 'http://x').searchParams
      const from = query.get('from')!
      return Response.json(response({
        from,
        through: query.get('through')!,
        items: [],
        summary: from === '2027-01-01' ? { ...summary, realizedIncome: '101.01' } : summary,
      }))
    })
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Dezembro de 2026')

    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    expect(await screen.findByText('Janeiro de 2027')).toBeTruthy()
    await waitFor(() => expect(calendarCalls(calls).at(-1)!.url).toContain('from=2027-01-01&through=2027-01-31'))
    await waitFor(() => expect(balanceCalls(calls).at(-1)!.url).toContain('from=2027-01-01&through=2027-01-31'))
    await waitFor(() => expect(within(screen.getByText('Entrou na conta em receitas').parentElement!).getByText(/↑ R\$\s101,01/)).toBeTruthy())

    fireEvent.click(screen.getByRole('button', { name: 'Mês anterior' }))
    expect(await screen.findByText('Dezembro de 2026')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Mês anterior' }))
    expect(await screen.findByText('Novembro de 2026')).toBeTruthy()

    fireEvent.click(screen.getByRole('button', { name: 'Mês atual' }))
    expect(await screen.findByText('Dezembro de 2026')).toBeTruthy()
    expect(screen.getByRole('gridcell', { name: /15\/12\/2026/ }).getAttribute('aria-pressed')).toBe('true')
  })

  it('consulta novamente ao filtrar por conta, receita e despesa', async () => {
    const calls = mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')

    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: itau.id } })
    await waitFor(() => expect(calendarCalls(calls).at(-1)!.url).toContain(`accountId=${itau.id}`))
    await waitFor(() => expect(balanceCalls(calls).at(-1)!.url).toContain(`accountId=${itau.id}`))

    fireEvent.change(screen.getByLabelText('Tipo'), { target: { value: 'Income' } })
    await waitFor(() => expect(calendarCalls(calls).at(-1)!.url).toContain('type=Income'))
    expect(calendarCalls(calls).at(-1)!.url).toContain(`accountId=${itau.id}`)

    fireEvent.change(screen.getByLabelText('Tipo'), { target: { value: 'Expense' } })
    await waitFor(() => expect(calendarCalls(calls).at(-1)!.url).toContain('type=Expense'))
    expect((screen.getByRole('option', { name: 'Nubank (inativa)' }) as HTMLOptionElement).value).toBe(nubank.id)
  })

  it('atualiza os totais usando a nova resposta da API', async () => {
    mockApi((url) =>
      Response.json(
        response({
          summary: url.includes('type=Expense')
            ? { ...summary, realizedIncome: '0.00', realizedExpense: '765.43' }
            : summary,
        }),
      ),
    )
    render(<FinancialCalendarPage workspaceId="family-1" />)
    const monthlySummary = await screen.findByLabelText('Resumo financeiro do mês')
    expect(within(monthlySummary).getByText(/↑ R\$\s9\.999\.999\.999\.999,99/)).toBeTruthy()

    fireEvent.change(screen.getByLabelText('Tipo'), { target: { value: 'Expense' } })

    await waitFor(() => expect(within(screen.getByText('Saiu da conta em despesas').parentElement!).getByText(/↓ R\$\s765,43/)).toBeTruthy())
    expect(screen.queryByText('Entrou na conta em receitas')).toBeNull()
  })

  it('abre próximos meses, respeita a conta e retorna ao calendário da competência escolhida', async () => {
    const calls = mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')

    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: itau.id } })
    fireEvent.click(screen.getByRole('radio', { name: 'Próximos meses' }))
    expect(await screen.findAllByRole('article')).toHaveLength(6)
    await waitFor(() => expect(monthlyCalls(calls).at(-1)!.url).toContain(`from=2026-12&accountId=${itau.id}`))

    fireEvent.click(screen.getByRole('button', { name: /Janeiro de 2027/ }))
    expect(await screen.findByText('Janeiro de 2027')).toBeTruthy()
    await waitFor(() => expect(calendarCalls(calls).at(-1)!.url).toContain('from=2027-01-01&through=2027-01-31'))
  })
})

describe('FinancialCalendarPage — erros, família e concorrência', () => {
  it('trata falha da API sem manter o calendário anterior', async () => {
    mockApi(() => new Response(null, { status: 503 }))
    render(<FinancialCalendarPage workspaceId="family-1" />)

    expect(await screen.findByRole('alert')).toHaveProperty(
      'textContent',
      'Falha ao carregar a agenda financeira (HTTP 503).',
    )
    expect(screen.queryByRole('grid')).toBeNull()
  })

  it('troca a família ativa, limpa filtros e consulta a nova família', async () => {
    const calls = mockApi()
    const view = render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByText('Salário recebido')
    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: itau.id } })
    await waitFor(() => expect(calendarCalls(calls).at(-1)!.url).toContain(`accountId=${itau.id}`))

    view.rerender(<FinancialCalendarPage key="family-2" workspaceId="family-2" />)

    await waitFor(() => expect(calendarCalls(calls).at(-1)!.url).toContain('/financial-workspaces/family-2/financial-calendar'))
    await waitFor(() => expect((screen.getByLabelText('Conta') as HTMLSelectElement).value).toBe(''))
  })

  it('descarta resposta obsoleta após troca rápida de família', async () => {
    let resolveOld!: (response: Response) => void
    const oldResponse = new Promise<Response>((resolve) => {
      resolveOld = resolve
    })
    mockApi((url) =>
      url.includes('/families/family-old/')
        ? oldResponse
        : Response.json(response({ items: [item({ id: 'new', description: 'Resposta nova' })] })),
    )
    const view = render(<FinancialCalendarPage workspaceId="family-old" />)
    await screen.findByText('Carregando agenda…')

    view.rerender(<FinancialCalendarPage workspaceId="family-new" />)
    expect(await screen.findByText('Resposta nova')).toBeTruthy()
    resolveOld(Response.json(response({ items: [item({ id: 'old', description: 'Resposta antiga' })] })))

    await Promise.resolve()
    expect(screen.queryByText('Resposta antiga')).toBeNull()
    expect(screen.getByText('Resposta nova')).toBeTruthy()
  })

  it('expõe Agenda na navegação principal sem remover as demais opções', async () => {
    const calls: Call[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input)
        calls.push({ url, init })
        if (url === '/auth/csrf') return Response.json({ token: 'synthetic-csrf' })
        if (url === '/api/me/financial-workspace') return Response.json({ id: 'workspace-1', ownerUserId: 'owner-1', name: 'Meu orçamento', type: 'Personal', isActive: true })
        if (url.includes('/financial-dashboard')) return new Response(null, { status: 503 })
        if (url === '/api/families') return Response.json([])
        if (url.includes('/accounts')) return Response.json([itau])
        if (url.includes('/credit-cards/invoice-overview')) return Response.json({ competence: '2026-12', today: '2026-12-10', cards: [], obligation: '0.00', paid: '0.00', remaining: '0.00', coverage: { complete: true, reasons: [] } })
        if (url.includes('/financial-calendar/balances')) return Response.json(balanceResponse())
        if (url.includes('/financial-calendar')) return Response.json(response())
        throw new Error(`URL inesperada: ${url}`)
      }),
    )
    render(<PersonalFinance />)

    const navigation = await screen.findByRole('navigation', { name: 'Navegação do orçamento pessoal' })
    expect(Array.from(navigation.querySelectorAll('.app-sidebar__group-toggle span:first-child')).map((label) => label.textContent)).toEqual([
      'Início', 'Agenda', 'Lançamentos', 'Contas e cartões', 'Orçamento', 'Compromissos', 'Futuro', 'Objetivos', 'Ajustes',
    ])
    fireEvent.click(within(navigation).getByRole('button', { name: 'Agenda' }))

    expect(await screen.findByRole('region', { name: 'Agenda' })).toBeTruthy()
    await waitFor(() => expect(calendarCalls(calls)).toHaveLength(1))
  })
})

describe('FinancialCalendarPage — evolução diária do saldo', () => {
  it('seleciona dia pelo gráfico com clique e teclado, sincroniza calendário e não escreve nem recalcula dinheiro', async () => {
    const calls = mockApi()
    const changed = vi.fn()
    render(<FinancialCalendarPage workspaceId="family-1" onChanged={changed} />)
    const future = await screen.findByRole('button', { name: /^Selecionar 20\/12\/2026:/ })
    const reads = balanceCalls(calls).length
    await screen.findByRole('gridcell', { name: /20\/12\/2026/ })
    fireEvent.click(future)
    expect(future.getAttribute('aria-pressed')).toBe('true')
    expect(screen.getByRole('gridcell', { name: /20\/12\/2026/ }).getAttribute('aria-pressed')).toBe('true')
    expect(screen.getByRole('heading', { name: 'Compromissos de 20/12/2026' })).toBeTruthy()
    const past = screen.getByRole('button', { name: /^Selecionar 14\/12\/2026:/ })
    fireEvent.keyDown(past, { key: ' ' })
    expect(past.getAttribute('aria-pressed')).toBe('true')
    fireEvent.keyDown(future, { key: 'Enter' })
    expect(future.getAttribute('aria-pressed')).toBe('true')
    expect(balanceCalls(calls)).toHaveLength(reads)
    expect(calls.every(call => !call.init?.method || call.init.method === 'GET')).toBe(true)
    expect(changed).not.toHaveBeenCalled()
  })

  it('explica que pendência histórica não compõe o saldo realizado', async () => {
    mockApi(undefined, () => Response.json(balanceResponse({ days: balanceResponse().days.map((day, index) => index === 0 ? { ...day, hasOverduePending: true } : day) })))
    render(<FinancialCalendarPage workspaceId="family-1" />)
    expect(await screen.findByText('Realizado · pendências vencidas não incluídas no saldo')).toBeTruthy()
    const row = screen.getByText('14/12/2026').closest('tr')!
    expect(within(row).getByText(/R\$\s1.000,00/)).toBeTruthy()
  })

  it('consulta o mês e conta selecionados e restaura a opção consolidada', async () => {
    const calls = mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByRole('group', { name: /Gráfico da evolução diária/ })
    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: itau.id } })
    await waitFor(() => expect(balanceCalls(calls).at(-1)?.url).toContain(`accountId=${itau.id}`))
    expect(screen.getByText(new RegExp(`^${itau.name} · .* · Histórico realizado e projeção`))).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    await waitFor(() => expect(balanceCalls(calls).at(-1)?.url).toContain('from=2027-01-01&through=2027-01-31'))
    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: '' } })
    await waitFor(() => expect(balanceCalls(calls).at(-1)?.url).not.toContain('accountId='))
    expect(await screen.findByText(/^Todas as contas · .* · Histórico realizado e projeção/)).toBeTruthy()
  })

  it('descarta saldo antigo e limpa conta ao trocar a família diretamente', async () => {
    let resolveOld!: (response: Response) => void
    const old = new Promise<Response>(resolve => { resolveOld = resolve })
    const calls = mockApi(undefined, url => url.includes('family-1') && url.includes('accountId=') ? old : Response.json(balanceResponse({ openingBalance: '222.22' })))
    const rendered = render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByRole('group', { name: /Gráfico da evolução diária/ })
    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: itau.id } })
    rendered.rerender(<FinancialCalendarPage workspaceId="family-2" />)
    await screen.findByRole('group', { name: /Gráfico da evolução diária/ })
    expect((screen.getByLabelText('Conta') as HTMLSelectElement).value).toBe('')
    expect(balanceCalls(calls).at(-1)?.url).toContain('family-2')
    expect(balanceCalls(calls).at(-1)?.url).not.toContain('accountId=')
    resolveOld(Response.json(balanceResponse({ openingBalance: '111.11' })))
    await Promise.resolve()
    expect(screen.queryByText(/R\$\s111,11/)).toBeNull()
  })

  it('exibe gráfico, indicadores e tabela acessível distinguindo realizado, projetado, negativo e vencidas', async () => {
    mockApi()
    const rendered = render(<FinancialCalendarPage workspaceId="family-1" />)

    expect(await screen.findByRole('group', { name: /Gráfico da evolução diária/ })).toBeTruthy()
    expect(screen.getByText('Histórico realizado')).toBeTruthy()
    expect(screen.getAllByText(/Projetado/).length).toBeGreaterThan(0)
    expect(screen.getAllByText(/inclui pendências vencidas/).length).toBeGreaterThan(0)
    expect(within(screen.getByText('Menor saldo projetado').parentElement!).getByText(/-R\$\s50,00/)).toBeTruthy()
    expect(screen.getByText('15/12/2026 (selecionado)')).toBeTruthy()
    expect(rendered.container.querySelector('.balance-chart__line--projected')).toBeTruthy()
    expect(rendered.container.querySelector('.balance-chart__point--negative')).toBeTruthy()
  })

  it('saldo que já está negativo hoje não ganha uma data de virada', async () => {
    mockApi(undefined, () => Response.json(balanceResponse({
      risk: { minimumProjectedBalance: '-50.00', firstNegativeProjectedDate: '2026-12-15', alreadyNegative: true, endingProjectedBalance: '500.00' },
    })))
    render(<FinancialCalendarPage workspaceId="family-1" />)

    expect((await screen.findByText('Primeiro saldo projetado negativo')).parentElement!.textContent).toBe('Primeiro saldo projetado negativoJá negativo')
  })

  it('destaca na evolução o dia selecionado no calendário', async () => {
    mockApi()
    const rendered = render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByRole('group', { name: /Gráfico da evolução diária/ })

    fireEvent.click(await screen.findByRole('gridcell', { name: /20\/12\/2026/ }))

    expect(screen.getByText('20/12/2026 (selecionado)')).toBeTruthy()
    const selected = rendered.container.querySelector('.balance-chart__point--selected')
    expect(selected?.querySelector('title')?.textContent).toMatch(/^20\/12\/2026:/)
  })

  it('F6: cada dia da grade mostra o saldo no fim do dia, com o valor exato no rótulo, e destaca os negativos', async () => {
    mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByRole('group', { name: /Gráfico da evolução diária/ })
    const negative = screen.getByRole('gridcell', { name: /^15\/12\/2026:/ })
    expect(negative.getAttribute('aria-label')).toMatch(/saldo projetado no fim do dia -R\$\s50,00$/)
    expect(negative.className).toContain('calendar-day--negative')
    expect(negative.querySelector('.calendar-day__balance--negative')?.textContent).toBe('−50')
    const realized = screen.getByRole('gridcell', { name: /^14\/12\/2026:/ })
    expect(realized.getAttribute('aria-label')).toMatch(/saldo no fim do dia R\$\s1\.000,00$/)
    expect(realized.className).not.toContain('calendar-day--negative')
    expect(realized.querySelector('.calendar-day__balance')?.textContent?.replace(/\s/g, ' ')).toBe('1 mil')
    // Dia sem ponto na evolução não inventa saldo.
    expect(screen.getByRole('gridcell', { name: /^16\/12\/2026:/ }).querySelector('.calendar-day__balance')).toBeNull()
  })

  it('preserva carregamento, apresenta erro próprio e não remove a agenda', async () => {
    let resolveBalances!: (response: Response) => void
    const pending = new Promise<Response>((resolve) => { resolveBalances = resolve })
    mockApi(undefined, () => pending)
    render(<FinancialCalendarPage workspaceId="family-1" />)

    expect(await screen.findByText('Calculando evolução do saldo…')).toBeTruthy()
    expect(await screen.findByText('Salário recebido')).toBeTruthy()
    resolveBalances(new Response(null, { status: 503 }))
    expect(await screen.findByRole('alert')).toHaveProperty(
      'textContent',
      'Falha ao carregar a evolução do saldo (HTTP 503).',
    )
    expect(screen.getByRole('grid')).toBeTruthy()
  })

  it('explica saldo indisponível sem apresentar total consolidado parcial', async () => {
    mockApi(undefined, () => Response.json(balanceResponse({
      openingBalance: null,
      unavailableReason: 'OpeningBalanceNotConfigured',
      days: balanceResponse().days.map((day) => ({
        ...day,
        income: null,
        expense: null,
        transferIn: null,
        transferOut: null,
        closingBalance: null,
        chartPosition: null,
        unavailableReason: 'OpeningBalanceNotConfigured',
      })),
      risk: { minimumProjectedBalance: null, firstNegativeProjectedDate: null, endingProjectedBalance: null },
    })))
    render(<FinancialCalendarPage workspaceId="family-1" />)

    expect(await screen.findByText(/Há conta sem saldo inicial configurado: o saldo não pode ser calculado/)).toBeTruthy()
    expect(screen.getByText('Indisponível.')).toBeTruthy()
    expect(screen.queryByRole('group', { name: /Gráfico da evolução diária/ })).toBeNull()
  })

  it('descarta resposta obsoleta ao trocar rapidamente a conta', async () => {
    let resolveOld!: (response: Response) => void
    const oldResponse = new Promise<Response>((resolve) => { resolveOld = resolve })
    mockApi(undefined, (url) => url.includes(`accountId=${itau.id}`)
      ? oldResponse
      : Response.json(url.includes(`accountId=${nubank.id}`)
        ? balanceResponse({ openingBalance: '222.00' })
        : balanceResponse()))
    render(<FinancialCalendarPage workspaceId="family-1" />)
    await screen.findByRole('group', { name: /Gráfico da evolução diária/ })

    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: itau.id } })
    fireEvent.change(screen.getByLabelText('Conta'), { target: { value: nubank.id } })
    await waitFor(() => expect(within(screen.getByText('Saldo no início do período').parentElement!).getByText(/R\$\s222,00/)).toBeTruthy())
    resolveOld(Response.json(balanceResponse({ openingBalance: '111.00' })))

    await Promise.resolve()
    expect(screen.queryByText(/R\$\s111,00/)).toBeNull()
  })
})

describe('FinancialCalendarPage — conta principal como seleção inicial (T09.3.3)', () => {
  it('abre na conta principal, sem consulta consolidada à toa, e o consolidado segue disponível', async () => {
    const calls = mockApi(undefined, undefined, undefined, [{ ...itau, isPrimary: true }, nubank])
    render(<FinancialCalendarPage workspaceId="family-1" />)

    const select = await screen.findByLabelText('Conta') as HTMLSelectElement
    await waitFor(() => expect(select.value).toBe('acc-itau'))
    await waitFor(() => expect(calendarCalls(calls).length).toBeGreaterThan(0))
    expect(calendarCalls(calls).every((call) => call.url.includes('accountId=acc-itau'))).toBe(true)
    expect(balanceCalls(calls).every((call) => call.url.includes('accountId=acc-itau'))).toBe(true)

    fireEvent.change(select, { target: { value: '' } })
    await waitFor(() => expect(calendarCalls(calls).some((call) => !call.url.includes('accountId='))).toBe(true))
    expect((screen.getByLabelText('Conta') as HTMLSelectElement).value).toBe('')
    expect(screen.getByRole('option', { name: 'Todas as contas' })).toBeTruthy()
  })

  it('sem conta principal a Agenda continua consolidada', async () => {
    const calls = mockApi()
    render(<FinancialCalendarPage workspaceId="family-1" />)

    await waitFor(() => expect(calendarCalls(calls).length).toBeGreaterThan(0))
    expect((screen.getByLabelText('Conta') as HTMLSelectElement).value).toBe('')
    expect(calendarCalls(calls).every((call) => !call.url.includes('accountId='))).toBe(true)
  })

  it('conta principal inativa nunca vira seleção inicial', async () => {
    const calls = mockApi(undefined, undefined, undefined, [{ ...itau, isPrimary: true, isActive: false }, nubank])
    render(<FinancialCalendarPage workspaceId="family-1" />)

    await waitFor(() => expect(calendarCalls(calls).length).toBeGreaterThan(0))
    expect((screen.getByLabelText('Conta') as HTMLSelectElement).value).toBe('')
  })
})

it('exibe na Agenda o débito pendente que compõe a projeção bancária', async () => {
  mockApi(undefined, () => Response.json(balanceResponse({
    pendingBankDebits: [
      { id: 'bank-1', accountId: itau.id, date: '2026-12-14', amount: '4200.00', description: 'Débito importado' },
    ],
  })))
  render(<FinancialCalendarPage workspaceId="family-1" />)

  fireEvent.click(await screen.findByRole('gridcell', { name: /14\/12\/2026: 1 acontecimento/ }))
  const events = screen.getByRole('region', { name: 'Compromissos de 14/12/2026' })
  expect(within(events).getByText('Débito importado')).toBeTruthy()
  expect(within(events).getByText(/4\.200,00/)).toBeTruthy()
  expect(within(events).queryByRole('button')).toBeNull()
})

it('exibe na Agenda os juros estimados do cheque especial, ditos como estimativa e sem ações', async () => {
  mockApi(undefined, () => Response.json(balanceResponse({
    projectedOverdraftCharges: [
      { accountId: itau.id, kind: 'Interest', date: '2026-12-16', amount: '720.00', description: 'Juros do cheque especial (estimativa)', usageFrom: '2026-11-15', usageThrough: '2026-12-14' },
    ],
  })))
  render(<FinancialCalendarPage workspaceId="family-1" />)

  fireEvent.click(await screen.findByRole('gridcell', { name: /16\/12\/2026: 1 acontecimento/ }))
  const events = screen.getByRole('region', { name: 'Compromissos de 16/12/2026' })
  expect(within(events).getByText('Juros do cheque especial (estimativa)')).toBeTruthy()
  expect(within(events).getByText(/720,00/)).toBeTruthy()
  expect(within(events).getByText(/sai quando o banco debitar/)).toBeTruthy()
  expect(within(events).queryByRole('button')).toBeNull()
})
