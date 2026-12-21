import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { FinancialRecurrences } from './FinancialRecurrences'

afterEach(() => { cleanup(); vi.restoreAllMocks() })
const recurrence = { id: 'r1', workspaceId: 'f1', accountId: 'a1', categoryId: 'c1', type: 'Expense', description: 'Internet', amount: '380.00', isEstimated: true, frequency: 'Monthly', interval: 1, startDate: '2026-11-10', endDate: null, occurrenceCount: null, dayOfMonth: 10, status: 'Active', currency: 'BRL', createdAt: '', updatedAt: '', archivedAt: null }
const json = (value: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } }))

const summary = { today: '2026-12-15', competence: '2026-12', activeCount: 1, pausedCount: 1, expenseInMonth: '380.00', incomeInMonth: '0.00', dueInNextSevenDays: 1,
  next: [{ recurrenceId: 'r1', date: '2026-12-18', amount: '380.00' }] }
let calls: Array<{ url: string; method: string }> = []

function mockApi(items: unknown[] = [], occurrences: unknown[] = [], loadedSummary: unknown = summary) {
  calls = []
  vi.stubGlobal('fetch', vi.fn((url: string, init?: RequestInit) => {
    calls.push({ url, method: init?.method ?? 'GET' })
    if (url === '/auth/csrf') return json({ token: 'csrf' })
    if (url.endsWith('/recurrences/summary')) return loadedSummary === null ? json({}, 500) : json(loadedSummary)
    if (url.endsWith('/r1/pause') && init?.method === 'POST') return json({ ...recurrence, status: 'Paused' })
    if (url.includes('/recurrences?')) return json(items)
    if (url.endsWith('/accounts?includeInactive=true')) return json([{ id: 'a1', name: 'Conta', isActive: true }])
    if (url.endsWith('/categories?includeInactive=true')) return json([{ id: 'c1', name: 'Internet', type: 'Expense', isActive: true }])
    if (url.includes('/occurrences?')) return json(occurrences)
    if (url.includes('/materializations?')) return json([])
    if (url.includes('/materialize') && init?.method === 'POST') return json({ recurrenceId: 'r1', createdCount: 1, existingCount: 0, items: [] })
    if (url.endsWith('/recurrences') && init?.method === 'POST') return json(recurrence, 201)
    return json([])
  }))
}

describe('FinancialRecurrences', () => {
  it('página-piloto do design system: sem repetir o título, um só botão principal e o filtro no cabeçalho', async () => {
    mockApi([recurrence])
    render(<FinancialRecurrences workspaceId="f1" />)
    await screen.findByRole('button', { name: 'Internet' })
    expect(screen.queryByRole('heading', { name: 'Recorrências' })).toBeNull() // o título fica só na barra superior
    const header = screen.getByRole('group', { name: 'Filtro e ações das recorrências' })
    expect(within(header).getByLabelText('Exibir')).toBeTruthy()
    expect(Array.from(document.querySelectorAll('.button--primary')).map(b => b.textContent)).toEqual(['Nova recorrência'])
  })

  it('exibe estado vazio e abre o cadastro', async () => {
    mockApi()
    render(<FinancialRecurrences workspaceId="f1" />)
    await screen.findByText('Nenhuma recorrência cadastrada.')
    fireEvent.click(screen.getByRole('button', { name: 'Cadastrar recorrência' }))
    expect(screen.getByRole('dialog')).toBeTruthy()
    expect(screen.getByRole('heading', { name: 'Nova recorrência' })).toBeTruthy()
  })

  it('lista recorrência e preserva o valor decimal como texto', async () => {
    mockApi([recurrence])
    render(<FinancialRecurrences workspaceId="f1" />)
    const recurrenceButton = await screen.findByRole('button', { name: 'Internet' })
    expect(screen.getAllByText(/R\$\s*380,00/).length).toBeGreaterThan(0)
    fireEvent.click(recurrenceButton)
    await waitFor(() => expect(screen.getByText(/ocorrência\(s\) calculada/)).toBeTruthy())
  })

  it('modelo F4: números do mês no topo e tabela com próxima data, valor, periodicidade, conta e situação; só ativas por padrão', async () => {
    mockApi([recurrence, { ...recurrence, id: 'r2', description: 'Academia', status: 'Paused' }, { ...recurrence, id: 'r3', description: 'Antiga', status: 'Archived' }])
    render(<FinancialRecurrences workspaceId="f1" />)
    const row = (await screen.findByRole('button', { name: 'Internet' })).closest('tr') as HTMLElement
    expect(within(row).getAllByRole('cell').map(cell => cell.textContent?.replace(/\s/g, ' '))).toEqual(['18/12/2026', 'R$ 380,00', 'Mensal', 'Conta', 'Ativa'])
    expect(screen.queryByRole('button', { name: 'Academia' })).toBeNull() // pausada fica fora do padrão "Ativas"
    expect(screen.getByRole('article', { name: 'Despesas recorrentes no mês' }).textContent).toMatch(/Despesas recorrentes em dezembroR\$\s*380,00/)
    expect(screen.getByRole('article', { name: 'Vencem nos próximos 7 dias' }).textContent).toContain('1')
    expect(screen.getByRole('article', { name: 'Recorrências ativas' }).textContent).toContain('1 pausada')
    fireEvent.change(screen.getByLabelText('Exibir'), { target: { value: 'inactive' } })
    expect(screen.getByRole('button', { name: 'Academia' })).toBeTruthy(); expect(screen.queryByRole('button', { name: 'Internet' })).toBeNull()
    fireEvent.change(screen.getByLabelText('Exibir'), { target: { value: 'all' } })
    expect(screen.getByRole('button', { name: 'Antiga' })).toBeTruthy()
  })

  it('lista com quantidade do filtro; no detalhe, só Editar fica à vista e as ações raras ficam em "Mais ações"', async () => {
    mockApi([recurrence]); render(<FinancialRecurrences workspaceId="f1" />)
    expect(await screen.findByText('1 recorrência em “Ativas”')).toBeTruthy()
    fireEvent.click((await screen.findByRole('button', { name: 'Internet' })).closest('tr')!.querySelector('td') as HTMLElement) // a linha inteira abre o detalhe
    const details = await screen.findByRole('heading', { level: 2, name: 'Internet' })
    const actions = details.closest('article') as HTMLElement
    expect(within(actions).getByRole('button', { name: 'Editar' })).toBeTruthy()
    expect(within(actions).queryByRole('button', { name: 'Arquivar' })).toBeNull(); expect(within(actions).queryByRole('button', { name: 'Encerrar' })).toBeNull()
    fireEvent.click(within(actions).getByRole('button', { name: 'Mais ações: Internet' }))
    expect(within(actions).getAllByRole('menuitem').map(item => item.textContent)).toEqual(['Pausar', 'Encerrar', 'Arquivar'])
    fireEvent.click(within(actions).getByRole('menuitem', { name: 'Pausar' }))
    await waitFor(() => expect(calls.some(call => call.url.endsWith('/r1/pause') && call.method === 'POST')).toBe(true))
  })

  it('pausa na própria linha e recarrega a tabela e os números', async () => {
    mockApi([recurrence])
    render(<FinancialRecurrences workspaceId="f1" />)
    const toggle = await screen.findByRole('switch', { name: 'Internet ativa' })
    expect(toggle.getAttribute('aria-checked')).toBe('true')
    const before = calls.filter(call => call.url.endsWith('/recurrences/summary')).length
    fireEvent.click(toggle)
    await waitFor(() => expect(calls.some(call => call.url.endsWith('/r1/pause') && call.method === 'POST')).toBe(true))
    await waitFor(() => expect(calls.filter(call => call.url.endsWith('/recurrences/summary')).length).toBeGreaterThan(before))
  })

  it('sem o resumo do servidor, a tabela continua e os números aparecem como indisponíveis', async () => {
    mockApi([recurrence], [], null)
    render(<FinancialRecurrences workspaceId="f1" />)
    const row = (await screen.findByRole('button', { name: 'Internet' })).closest('tr') as HTMLElement
    expect(within(row).getAllByRole('cell')[0].textContent).toBe('—') // sem inventar a próxima data
    expect(screen.getByRole('article', { name: 'Despesas recorrentes no mês' }).textContent).toContain('Indisponível')
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('identifica destino cartão e não oferece conversão pelo formulário bancário', async () => {
    mockApi([{ ...recurrence, accountId: null, creditCardId: 'card-1' }])
    render(<FinancialRecurrences workspaceId="f1" />)
    fireEvent.click(await screen.findByRole('button', { name: 'Internet' }))
    expect(screen.getByText('Cartão de crédito')).toBeTruthy()
    expect(screen.getByText('card-1')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Editar' })).toBeNull()
  })

})
