import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { FinancialAccount } from '../api/accounts'
import type { FoodProvision } from '../api/projection'
import { workingDays } from './monthlyPlanFixtures'
import { foodProvision } from './projectionFixtures'
import { SettingsLink, SettingsNavigation } from './SettingsLink'
import { WorkspaceSettings } from './WorkspaceSettings'

const json = (value: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } }))
const category = (id: string, name: string, type: string) => ({ id, name, type, parentId: null, isActive: true, isSystem: false })
const categories = [category('cat-f', 'Alimentação', 'Expense'), category('cat-m', 'Mercado', 'Expense'), category('cat-s', 'Salário', 'Income')]
const account = (over: Partial<FinancialAccount>): FinancialAccount => ({ id: 'a1', name: 'Conta A', institution: 'Banco A', type: 'Checking', financialScope: 'PF', responsible: null,
  openingBalance: '10.00', openingBalanceDate: '2026-10-01', overdraftLimit: '5000.00', overdraftMonthlyRate: '8.00', overdraftInterestDay: 15, isActive: true, currency: 'BRL', createdAt: '2026-10-10T00:00:00Z', ...over })
const accounts = [account({}), account({ id: 'a2', name: 'Conta B', overdraftLimit: null, overdraftMonthlyRate: null, overdraftInterestDay: null }), account({ id: 'a3', name: 'Carteira', type: 'Cash' })]

interface Stubs { write?: (url: URL, init: RequestInit) => FoodProvision; accounts?: () => FinancialAccount[]; save?: () => Response }
const stub = (stubs: Stubs = {}) => {
  let food = foodProvision
  const fetchMock = vi.fn((input: string, init: RequestInit = {}) => {
    const url = new URL(String(input), 'http://x'); const method = init.method ?? 'GET'
    if (url.pathname === '/auth/csrf') return json({ token: 'csrf' })
    if (url.pathname.endsWith('/categories')) return json(categories)
    if (url.pathname.endsWith('/accounts')) return json(stubs.accounts?.() ?? accounts)
    if (url.pathname.includes('/accounts/')) return stubs.save ? Promise.resolve(stubs.save()) : json(accounts[0])
    if (url.pathname.endsWith('/monthly-plan/working-days')) return json(workingDays)
    if (url.pathname.includes('/monthly-plan/food-provision')) { if (method !== 'GET') food = stubs.write?.(url, init) ?? food; return json(food) }
    return json({}, 404)
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}
const calls = (fetchMock: ReturnType<typeof stub>, method: string, part: string) =>
  fetchMock.mock.calls.filter(([input, init]) => (init?.method ?? 'GET') === method && new URL(String(input), 'http://x').pathname.includes(part))

const changed = vi.fn(); const select = vi.fn(); const navigate = vi.fn()
beforeEach(() => vi.clearAllMocks())
afterEach(() => { cleanup(); vi.unstubAllGlobals() })
const openCalculation = async (stubs: Stubs = {}, automation = false) => {
  const fetchMock = stub(stubs)
  render(<WorkspaceSettings workspaceId="w" tab="calculation" competence="2026-12" onSelect={select} onNavigate={navigate} automation={automation} onChanged={changed} onReset={vi.fn()} />)
  await screen.findByText('Conta A')
  return fetchMock
}

describe('Configurações (FINUX-60)', () => {
  it('Cálculo reúne cheque especial, provisão, receita PJ e atalhos; carregar não grava nada e a ação destrutiva fica em outra aba', async () => {
    const fetchMock = await openCalculation({}, true)
    expect(screen.getAllByRole('tab').map(tab => tab.textContent)).toEqual(['Cálculo', 'Dias úteis', 'Família e avisos', 'Apagar dados'])
    expect(screen.getByText('Provisão de alimentação no cartão')).toBeTruthy()
    expect(screen.getByText(/Previsão de receita/, { selector: 'summary, summary *' })).toBeTruthy()
    for (const [name, target] of [['Metas do Orçamento', 'budgets'], ['Categorias', 'categories'], ['Automação', 'automation']]) {
      fireEvent.click(screen.getByRole('button', { name })); expect(navigate).toHaveBeenLastCalledWith(target)
    }
    expect(screen.queryByText(/Resetar orçamento/)).toBeNull()
    expect(fetchMock.mock.calls.filter(([, init]) => (init?.method ?? 'GET') !== 'GET')).toEqual([])
  })

  it('trocar o mês ou a aba mantém o outro, para o endereço reproduzir a tela', async () => {
    await openCalculation()
    fireEvent.change(screen.getByLabelText('Competência'), { target: { value: '2027-02' } })
    expect(select).toHaveBeenLastCalledWith('calculation', '2027-02')
    fireEvent.click(screen.getByRole('tab', { name: 'Dias úteis' }))
    expect(select).toHaveBeenLastCalledWith('days', '2026-12')
  })

  it('a ligação leva à aba e ao mês; sem o site em volta é só texto', () => {
    const open = vi.fn()
    const view = render(<SettingsNavigation.Provider value={open}><SettingsLink tab="days" competence="2026-12">dias úteis</SettingsLink></SettingsNavigation.Provider>)
    fireEvent.click(screen.getByRole('button', { name: 'dias úteis' }))
    expect(open).toHaveBeenCalledWith('days', '2026-12')
    view.rerender(<SettingsLink>dias úteis</SettingsLink>)
    expect(screen.queryByRole('button')).toBeNull(); expect(screen.getByText('dias úteis')).toBeTruthy()
  })
})

describe('Cheque especial', () => {
  it('mostra os termos de cada conta bancária e diz quando falta a taxa', async () => {
    await openCalculation()
    const list = screen.getByText('Conta A').closest('ul')!
    expect(list.textContent!.replace(/\u00a0/g, ' ')).toContain('Limite R$ 5.000,00 · juros de 8,00% ao mês, debitados no dia 15')
    expect(list.textContent).toContain('sem taxa: juros e IOF não são estimados')
    expect(screen.queryByText('Carteira')).toBeNull() // dinheiro não tem cheque especial
  })

  it('salva os três valores sobre a versão atual da conta, sem desfazer o que mudou em Contas', async () => {
    let name = 'Conta A'
    const fetchMock = await openCalculation({ accounts: () => [account({ name }), accounts[1]] })
    fireEvent.click(screen.getByRole('button', { name: 'Editar cheque especial de Conta A' }))
    name = 'Conta renomeada'
    fireEvent.change(screen.getByLabelText('Taxa de juros (% ao mês)'), { target: { value: '7,50' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    await waitFor(() => expect(changed).toHaveBeenCalledTimes(1))
    const [call] = calls(fetchMock, 'PUT', '/accounts/a1')
    expect(JSON.parse(String(call[1]!.body))).toMatchObject({ name: 'Conta renomeada', openingBalance: '10.00', openingBalanceDate: '2026-10-01', overdraftLimit: '5000.00', overdraftMonthlyRate: '7.50', overdraftInterestDay: 15 })
  })

  it('taxa e dia vão juntos: só um deles é recusado antes de enviar', async () => {
    const fetchMock = await openCalculation()
    fireEvent.click(screen.getByRole('button', { name: 'Editar cheque especial de Conta B' }))
    fireEvent.change(screen.getByLabelText('Taxa de juros (% ao mês)'), { target: { value: '8,00' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(await screen.findByText('Informe o dia do débito dos juros.')).toBeTruthy()
    fireEvent.change(screen.getByLabelText(/Limite contratado/), { target: { value: '-1,00' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(await screen.findByText('O limite de cheque especial não pode ser negativo.')).toBeTruthy()
    expect(calls(fetchMock, 'PUT', '/accounts')).toHaveLength(0)
  })

  it('recusa do servidor aparece no formulário e não conta como salvo', async () => {
    await openCalculation({ save: () => new Response(JSON.stringify({ errors: { overdraftMonthlyRate: ['A taxa deve ficar entre 0 e 30.'] } }), { status: 400, headers: { 'Content-Type': 'application/json' } }) })
    fireEvent.click(screen.getByRole('button', { name: 'Editar cheque especial de Conta A' }))
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(within(screen.getByRole('form', { name: 'Cheque especial de Conta A' })).getByText(/Salvando|A taxa/)).toBeTruthy()
    expect(await screen.findByText('A taxa deve ficar entre 0 e 30.')).toBeTruthy()
    expect(changed).not.toHaveBeenCalled()
  })
})

describe('Provisão de alimentação', () => {
  it('carrega o valor de referência sem gravar nada e sinaliza que ainda não foi configurado', async () => {
    const fetchMock = await openCalculation()
    await screen.findByLabelText('Valor mensal padrão da provisão')
    expect((screen.getByLabelText('Valor mensal padrão da provisão') as HTMLInputElement).value).toBe('2000,00')
    expect(screen.getByText(/ainda não gravado/)).toBeTruthy()
    expect((screen.getByRole('checkbox', { name: 'Alimentação' }) as HTMLInputElement).checked).toBe(true)
    expect(screen.queryByRole('checkbox', { name: 'Salário' })).toBeNull()
    expect(fetchMock.mock.calls.filter(([, init]) => (init?.method ?? 'GET') !== 'GET')).toEqual([])
  })

  it('salva valor e categorias por identificador e atualiza a projeção', async () => {
    const fetchMock = await openCalculation({ write: () => ({ monthlyAmount: '2500.00', amountConfigured: true, categoryIds: ['cat-f', 'cat-m'], categoriesInferred: false, monthAmounts: {} }) })
    await screen.findByLabelText('Valor mensal padrão da provisão')
    fireEvent.change(screen.getByLabelText('Valor mensal padrão da provisão'), { target: { value: '2.500,00' } })
    fireEvent.click(screen.getByRole('checkbox', { name: 'Mercado' }))
    fireEvent.click(screen.getByRole('button', { name: 'Salvar provisão' }))
    await waitFor(() => expect(calls(fetchMock, 'PUT', '/food-provision')).toHaveLength(1))
    expect(JSON.parse(String(calls(fetchMock, 'PUT', '/food-provision')[0][1]!.body))).toEqual({ monthlyAmount: '2500.00', categoryIds: ['cat-f', 'cat-m'] })
    await waitFor(() => expect(changed).toHaveBeenCalledTimes(1)) // avisa as telas que mostram a projeção
  })

  it('ajusta uma competência e restaura o padrão', async () => {
    const fetchMock = await openCalculation({ write: (url, init) => init.method === 'DELETE'
      ? { ...foodProvision, amountConfigured: true, monthAmounts: {} }
      : { ...foodProvision, amountConfigured: true, monthAmounts: { [decodeURIComponent(url.pathname.split('/').pop()!)]: '3000.00' } } })
    await screen.findByLabelText('Valor mensal padrão da provisão')
    const month = '2026-12'
    const input = screen.getByLabelText(/Valor da provisão em/)
    fireEvent.change(input, { target: { value: '3000,00' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ajustar competência' }))
    await waitFor(() => expect(calls(fetchMock, 'PUT', `/food-provision/months/${month}`)).toHaveLength(1))
    expect(JSON.parse(String(calls(fetchMock, 'PUT', `/food-provision/months/${month}`)[0][1]!.body))).toEqual({ monthlyAmount: '3000.00' })
    const restore = await screen.findByRole('button', { name: 'Voltar ao valor padrão' })
    await waitFor(() => expect((restore as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(restore)
    await waitFor(() => expect(calls(fetchMock, 'DELETE', `/food-provision/months/${month}`)).toHaveLength(1))
  })

  it('recusa valor inválido sem chamar a API e exige ao menos uma categoria', async () => {
    const fetchMock = await openCalculation()
    await screen.findByLabelText('Valor mensal padrão da provisão')
    fireEvent.change(screen.getByLabelText('Valor mensal padrão da provisão'), { target: { value: 'abc' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar provisão' }))
    expect((await screen.findByRole('alert')).textContent).toContain('Valor inválido')
    expect(calls(fetchMock, 'PUT', '/food-provision')).toHaveLength(0)
    fireEvent.click(screen.getByRole('checkbox', { name: 'Alimentação' }))
    expect((screen.getByRole('button', { name: 'Salvar provisão' }) as HTMLButtonElement).disabled).toBe(true)
  })
})
