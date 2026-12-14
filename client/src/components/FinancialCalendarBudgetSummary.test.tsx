import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { getBudgetExecution, listBudgets } from '../api/budgets'
import type { FinancialBudget, FinancialBudgetExecution } from '../api/budgets'
import { FinancialCalendarBudgetSummary } from './FinancialCalendarBudgetSummary'

import { getBudgetSummary, type BudgetSummary } from '../api/overview'

vi.mock('../api/budgets', () => ({ listBudgets: vi.fn(), getBudgetExecution: vi.fn() }))
vi.mock('../api/overview', () => ({ getBudgetSummary: vi.fn() }))

const summary = (over: Partial<BudgetSummary> = {}): BudgetSummary => ({
  state: 'Complete', competence: '2026-10', scopeKind: 'pf', notes: [], reasons: [], totalTargetOrigin: 'Inherited', totalTargetFrom: '2026-09',
  total: { targetDefined: true, target: '12500.00', realized: '10572.61', committed: '3958.46', estimated: '0.00', projected: '14531.07', margin: null, excess: '2031.07',
    realizedPercent: '84.6', projectedPercent: '116.2', status: 'Exceeded' },
  ...over,
})

const budget = (targets: FinancialBudget['targets']): FinancialBudget => ({
  id: 'budget-1', competence: '2026-10', description: null, isArchived: false, totalPlannedAmount: '300.00',
  targets, createdAt: '', updatedAt: '', archivedAt: null,
})

const execution = (targets: FinancialBudgetExecution['targets']): FinancialBudgetExecution => ({
  budgetId: 'budget-1', competence: '2026-10',
  categories: {
    planned: '300.00', consumed: '280.00', realized: '280.00', committed: '40.00', projectedConsumption: '320.00', available: '20.00', availableProjected: '-20.00', exceededAmount: '0.00', exceededProjected: '20.00',
    consumptionPercentage: '93.33', projectedPercentage: '106.67', status: 'ApproachingLimit', projectedStatus: 'Exceeded', alertMessage: 'O consumo ultrapassou o limite.', approachingCount: 1, reachedCount: 1, exceededCount: 1, targetCount: 3,
  },
  targets,
})

const target = (id: string, name: string): FinancialBudget['targets'][number] => ({
  id, name, plannedAmount: '100.00', groupingType: 'Category', category: { id: `cat-${id}`, name, isActive: true }, isArchived: false, createdAt: '', updatedAt: '', archivedAt: null,
})

const targetExecution = (targetId: string, categoryId: string, status: FinancialBudgetExecution['targets'][number]['status'], projectedConsumption: string): FinancialBudgetExecution['targets'][number] => ({
  targetId, categoryId, groupingType: 'Category', planned: '100.00', consumed: projectedConsumption, realized: projectedConsumption, creditCardCommitted: '0.00', committed: '0.00', projectedConsumption,
  available: status === 'Exceeded' ? '0.00' : '20.00', availableProjected: status === 'Exceeded' ? '0.00' : '20.00', exceededAmount: status === 'Exceeded' ? '10.00' : '0.00', exceededProjected: status === 'Exceeded' ? '10.00' : '0.00',
  consumptionPercentage: '80.00', projectedPercentage: '80.00', status, projectedStatus: status, coverage: { estimatedCompetenceCount: 0, undefinedNatureCount: 0, undefinedNatureAmount: '0.00', noCards: false },
  alertMessage: status === 'Exceeded' ? 'O consumo ultrapassou o limite.' : 'O consumo está próximo do limite.',
})

afterEach(() => { cleanup(); vi.clearAllMocks() })

describe('FinancialCalendarBudgetSummary', () => {
  it('apresenta totais da API e ordena categorias críticas por severidade', async () => {
    const targets = [target('approaching', 'Academia'), target('exceeded', 'Aluguel'), target('reached', 'Mercado')]
    vi.mocked(listBudgets).mockResolvedValue([budget(targets)])
    vi.mocked(getBudgetExecution).mockResolvedValue(execution([
      targetExecution('approaching', 'cat-approaching', 'ApproachingLimit', '80.00'),
      targetExecution('reached', 'cat-reached', 'LimitReached', '100.00'),
      targetExecution('exceeded', 'cat-exceeded', 'Exceeded', '110.00'),
    ]))
    vi.mocked(getBudgetSummary).mockResolvedValue(summary())
    render(<FinancialCalendarBudgetSummary workspaceId="family-1" competence="2026-10-01" onNavigateToBudgets={vi.fn()} />)
    expect((await screen.findAllByText('Orçamento excedido')).length).toBeGreaterThanOrEqual(2)
    // O total é o do orçamento PF efetivo (o mesmo da Visão Geral e do Orçamento), não a soma das metas de categoria registradas à parte.
    expect(screen.getByText(/12\.500,00/)).toBeTruthy(); expect(screen.getByText(/14\.531,07/)).toBeTruthy(); expect(screen.getByText(/2\.031,07/)).toBeTruthy()
    expect(screen.queryByText(/300,00/)).toBeNull()
    const names = screen.getAllByRole('listitem').map((item) => item.textContent)
    expect(names[0]).toContain('Aluguel')
    expect(names[1]).toContain('Mercado')
    expect(names[2]).toContain('Academia')
    expect(screen.getByText('Independente dos filtros da Agenda')); expect(screen.getByText(/^Todas as contas PF · /)).toBeTruthy()
  })

  it('orçamento herdado do padrão, sem metas registradas à parte no mês: mostra o total e não diz que falta orçamento', async () => {
    vi.mocked(listBudgets).mockResolvedValue([])
    vi.mocked(getBudgetSummary).mockResolvedValue(summary({ total: { ...summary().total!, excess: null, margin: '500.00', projected: '12000.00', projectedPercent: '96.0', status: 'WithinBudget' } }))
    render(<FinancialCalendarBudgetSummary workspaceId="family-1" competence="2026-12-01" onNavigateToBudgets={vi.fn()} />)
    expect(await screen.findByText('Dentro do orçamento')).toBeTruthy()
    expect(screen.getByText(/12\.000,00/)).toBeTruthy(); expect(screen.getByText('Disponível')).toBeTruthy()
    expect(screen.queryByText(/Nenhuma meta de gastos definida/)).toBeNull(); expect(screen.queryByText('Categorias que exigem atenção')).toBeNull()
  })

  it('informa ausência de meta e permite navegar preservando competência', async () => {
    vi.mocked(listBudgets).mockResolvedValue([])
    vi.mocked(getBudgetSummary).mockResolvedValue(summary({ state: 'TargetNotDefined', total: { ...summary().total!, targetDefined: false, target: null, status: 'NoTarget' } }))
    const navigate = vi.fn()
    render(<FinancialCalendarBudgetSummary workspaceId="family-1" competence="2026-11-01" onNavigateToBudgets={navigate} />)
    expect(await screen.findByText('Nenhuma meta de gastos definida para esta competência.')).toBeTruthy()
    screen.getByRole('button', { name: 'Ir para Orçamentos' }).click()
    expect(navigate).toHaveBeenCalledWith('2026-11')
  })
})
