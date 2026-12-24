import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { ApiRequestError } from '../../api/apiErrors'
import { FinancialGoals } from '../FinancialGoals'

const api = vi.hoisted(() => ({
  listGoals: vi.fn(), getGoalSummary: vi.fn(), getGoalAvailability: vi.fn(), getProgress: vi.fn(), listAllocations: vi.fn(), createGoal: vi.fn(), updateGoal: vi.fn(), getReserveBase: vi.fn(),
  createContribution: vi.fn(), createWithdrawal: vi.fn(), archiveGoal: vi.fn(), cancelAllocation: vi.fn(), changeGoal: vi.fn(),
}))
const accountApi = vi.hoisted(() => ({ listAccounts: vi.fn() }))
const itemsApi = vi.hoisted(() => ({ getCompositionItems: vi.fn() }))
vi.mock('../../api/goals', () => api)
vi.mock('../../api/accounts', () => accountApi)
vi.mock('../../api/overview', () => itemsApi)

const reserve = (overrides = {}) => ({ id: 'g1', workspaceId: 'w', name: 'Reserva', description: null, goalType: 'EmergencyFund', targetAmount: '12000.00', targetDate: null, priority: 'High', status: 'Active',
  currency: 'BRL', createdAt: '', updatedAt: '', completedAt: null, archivedAt: null, targetMonths: 6, targetBasis: 'Current', targetBasisReason: null, ...overrides })
const base = { state: 'Partial', monthlyAverage: '2000.00', months: [{ competence: '2026-09', total: '1900.00' }, { competence: '2026-10', total: '2000.00' }, { competence: '2026-11', total: '2100.00' }], reasons: ['UncategorizedExpenses'] }
const noBase = { state: 'Unavailable', monthlyAverage: null, months: [], reasons: ['NoEssentialCategories'] }
const text = (element: Element | null | undefined) => (element?.textContent ?? '').replace(/\u00a0/g, ' ')
const availability = (realized: string, allocated: string, free: string) => [{ financialAccountId: 'a1', realizedBalance: realized, allocatedAmount: allocated, unallocatedBalance: free }]

beforeEach(() => {
  vi.clearAllMocks()
  api.listGoals.mockResolvedValue([reserve()])
  api.getReserveBase.mockResolvedValue(base)
  api.getGoalSummary.mockResolvedValue({ allocatedToGoals: '3000.00', realizedBalance: '5000.00', unallocatedRealizedBalance: '2000.00', activeGoals: 1, completedGoals: 0, pausedGoals: 0, coverageComplete: true, accounts: [] })
  api.getGoalAvailability.mockResolvedValue(availability('5000.00', '3000.00', '2000.00'))
  api.getProgress.mockResolvedValue({ goalId: 'g1', targetAmount: '12000.00', allocatedAmount: '3000.00', remainingToTarget: '9000.00', progressPercentage: '25.00', isFunded: false })
  api.listAllocations.mockResolvedValue([])
  api.createGoal.mockResolvedValue({}); api.updateGoal.mockResolvedValue({})
  accountApi.listAccounts.mockResolvedValue([{ id: 'a1', name: 'Conta Exemplo', isPrimary: true }])
  itemsApi.getCompositionItems.mockResolvedValue({ official: null, items: [] })
})
afterEach(cleanup)
const card = () => screen.findByRole('listitem', { name: 'Objetivo Reserva' })

it('mostra a conta da meta em meses e, no detalhe, a média com os três meses e o caminho para as categorias', async () => {
  const choose = vi.fn()
  render(<FinancialGoals workspaceId="w" onChooseEssentials={choose} />)
  await waitFor(async () => expect(text(await card())).toContain('Meta de 6 meses × R$ 2.000,00 de despesa essencial por mês.'))
  fireEvent.click(screen.getByRole('button', { name: 'Ver detalhe de Reserva' }))
  const section = await screen.findByRole('region', { name: 'Base de despesas essenciais' })
  expect(within(section).getAllByRole('listitem').map(text)).toEqual(['Setembro de 2026R$ 1.900,00', 'Outubro de 2026R$ 2.000,00', 'Novembro de 2026R$ 2.100,00'])
  expect(text(section)).toContain('a média pode ser maior')
  expect(text(section)).toContain('o percentual pode cair sem nenhuma retirada')
  fireEvent.click(within(section).getByRole('button', { name: 'Escolher despesas essenciais' }))
  expect(choose).toHaveBeenCalled()
})

it('sem a média, diz que vale o último valor salvo e por quê', async () => {
  api.listGoals.mockResolvedValue([reserve({ targetBasis: 'Saved', targetBasisReason: 'NoEssentialCategories' })])
  api.getReserveBase.mockResolvedValue(noBase)
  render(<FinancialGoals workspaceId="w" />)
  expect(text(await card())).toContain('com o último valor salvo. Nenhuma categoria está marcada como essencial.')
})

it('cria a reserva em meses sem enviar valor, e em valor aceitando o formato brasileiro', async () => {
  render(<FinancialGoals workspaceId="w" />)
  await card()
  fireEvent.click(screen.getByRole('button', { name: 'Novo objetivo' }))
  let form = within(screen.getByRole('dialog', { name: 'Novo objetivo' }))
  fireEvent.change(form.getByLabelText('Nome'), { target: { value: 'Colchão' } })
  fireEvent.change(form.getByLabelText('Modalidade'), { target: { value: 'EmergencyFund' } })
  await waitFor(() => expect(text(screen.getByRole('dialog'))).toContain('Sua média essencial é de R$ 2.000,00 por mês'))
  fireEvent.change(form.getByLabelText('Meses de despesa essencial'), { target: { value: '9' } })
  fireEvent.click(form.getByRole('button', { name: 'Criar objetivo' }))
  await waitFor(() => expect(api.createGoal).toHaveBeenCalledWith('w', expect.objectContaining({ goalType: 'EmergencyFund', targetMonths: 9, targetAmount: null })))
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

  fireEvent.click(screen.getByRole('button', { name: 'Novo objetivo' }))
  form = within(screen.getByRole('dialog', { name: 'Novo objetivo' }))
  fireEvent.change(form.getByLabelText('Nome'), { target: { value: 'Viagem' } })
  fireEvent.change(form.getByLabelText('Valor-alvo'), { target: { value: '10.000,50' } })
  fireEvent.click(form.getByRole('button', { name: 'Criar objetivo' }))
  await waitFor(() => expect(api.createGoal).toHaveBeenLastCalledWith('w', expect.objectContaining({ goalType: 'Other', targetMonths: null, targetAmount: '10000.50' })))
})

it('recusa valor inválido sem chamar o servidor e mantém o painel aberto quando o servidor recusa', async () => {
  api.createGoal.mockRejectedValue(new ApiRequestError('Ainda não há média de despesas essenciais.', 'validation', { status: 400 }))
  render(<FinancialGoals workspaceId="w" />)
  await card()
  fireEvent.click(screen.getByRole('button', { name: 'Novo objetivo' }))
  const form = within(screen.getByRole('dialog', { name: 'Novo objetivo' }))
  fireEvent.change(form.getByLabelText('Nome'), { target: { value: 'X' } })
  fireEvent.change(form.getByLabelText('Valor-alvo'), { target: { value: 'abc' } })
  fireEvent.click(form.getByRole('button', { name: 'Criar objetivo' }))
  expect(text(await form.findByRole('alert'))).toContain('Valor inválido')
  expect(api.createGoal).not.toHaveBeenCalled()
  fireEvent.change(form.getByLabelText('Valor-alvo'), { target: { value: '100' } })
  fireEvent.click(form.getByRole('button', { name: 'Criar objetivo' }))
  await waitFor(() => expect(text(form.getByRole('alert'))).toContain('Ainda não há média de despesas essenciais.'))
})

it('edita um objetivo em valor para meses, preservando os outros campos', async () => {
  api.listGoals.mockResolvedValue([reserve({ targetMonths: null, targetBasis: null, targetAmount: '5000.00', targetDate: '2027-12-31', description: 'nota' })])
  render(<FinancialGoals workspaceId="w" />)
  await card()
  fireEvent.click(screen.getByRole('button', { name: 'Ver detalhe de Reserva' }))
  fireEvent.click(await screen.findByRole('button', { name: 'Editar' }))
  const form = within(screen.getByRole('dialog', { name: 'Editar objetivo' }))
  expect((form.getByLabelText('Valor-alvo') as HTMLInputElement).value).toBe('5000,00')
  fireEvent.click(form.getByLabelText('Em meses'))
  fireEvent.click(form.getByRole('button', { name: 'Salvar' }))
  await waitFor(() => expect(api.updateGoal).toHaveBeenCalledWith('w', 'g1', { name: 'Reserva', description: 'nota', goalType: 'EmergencyFund', targetAmount: null, targetMonths: 6, targetDate: '2027-12-31', priority: 'High' }))
})

it('mostra o custo do crédito ao lado da reserva só com uso do limite, e nunca o esconde quando não pôde calcular', async () => {
  itemsApi.getCompositionItems.mockResolvedValue({ official: '85.40', items: [{ account: 'Conta Exemplo' }, { account: 'Conta Exemplo' }] })
  const view = render(<FinancialGoals workspaceId="w" />)
  await waitFor(async () => expect(text(await card())).toContain('O cheque especial custa R$ 85,40 em juros e IOF neste mês (Conta Exemplo).'))
  expect(itemsApi.getCompositionItems.mock.calls[0].slice(2, 4)).toEqual([{ kind: 'primary' }, 'OverdraftCost'])
  view.unmount()

  itemsApi.getCompositionItems.mockResolvedValue({ official: null, items: [] })
  const without = render(<FinancialGoals workspaceId="w" />)
  await waitFor(() => expect(itemsApi.getCompositionItems).toHaveBeenCalledTimes(2))
  expect(text(await card())).not.toContain('cheque especial')
  without.unmount()

  api.getGoalAvailability.mockResolvedValue(availability('-500.00', '0.00', '-500.00'))
  render(<FinancialGoals workspaceId="w" />)
  await waitFor(async () => expect(text(await card())).toContain('o custo do crédito não pôde ser calculado'))
})

it.each([
  ['-500.00', '0.00', '-500.00', 'Conta Exemplo está com saldo negativo (-R$ 500,00): esse valor é devido ao banco e reduz o não alocado.'],
  ['-500.00', '300.00', '-800.00', 'Os R$ 300,00 reservados nela não têm saldo que os sustente.'],
  ['200.00', '300.00', '-100.00', 'Conta Exemplo tem R$ 300,00 reservados, mais do que o saldo de R$ 200,00.'],
])('explica o não alocado negativo: saldo %s, reservado %s', async (realized, allocated, free, expected) => {
  api.getGoalAvailability.mockResolvedValue(availability(realized, allocated, free))
  api.getGoalSummary.mockResolvedValue({ allocatedToGoals: allocated, realizedBalance: realized, unallocatedRealizedBalance: free, activeGoals: 1, completedGoals: 0, pausedGoals: 0, coverageComplete: false, accounts: [] })
  render(<FinancialGoals workspaceId="w" />)
  await waitFor(() => expect(screen.getAllByRole('status').map(text).join(' ')).toContain(expected))
  // Negativo explicado não é falta de cálculo.
  expect(screen.queryByText(/não pôde ser calculado por completo/)).toBeNull()
})
