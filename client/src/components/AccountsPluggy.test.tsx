import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { FinancialAccount } from '../api/accounts'
import { Accounts } from './Accounts'

const api = vi.hoisted(() => ({
  isPluggyIntegrationAvailable: vi.fn(), listIntegrationConnections: vi.fn(), listAvailableAccounts: vi.fn(), linkAccount: vi.fn(), getLinkDetail: vi.fn(),
  applyOpeningBalanceSuggestion: vi.fn(), reprocessImported: vi.fn(), listReview: vi.fn(), resolveReview: vi.fn(), listLinks: vi.fn(),
  getCategorizationOverview: vi.fn(), runCategorization: vi.fn(), applyCardScheduleSuggestion: vi.fn(),
}))
vi.mock('../api/pluggyIntegration', () => api)

const manual: FinancialAccount = {
  id: 'a1', name: 'Carteira', institution: null, type: 'Cash', financialScope: 'PF', responsible: null, openingBalance: null, openingBalanceDate: null, isActive: true,
  currency: 'BRL', createdAt: '2026-10-10T00:00:00Z', origin: 'Manual', integration: null,
}
const integrated: FinancialAccount = {
  ...manual, id: 'a2', name: 'Itaú corrente', institution: 'Itaú', type: 'Checking', origin: 'Pluggy',
  integration: { linkId: 'l1', connectionId: 'c1', displayName: 'Itaú · Conta corrente ••••6789', institutionName: 'Itaú', status: 'Active', lastSyncedAt: '2026-10-28T11:30:00Z', importFrom: null, observedBalance: '1500.75', observedAt: '2026-10-28T10:00:00Z' },
}

function mockFetch() {
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input)
    if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
    if (/\/balance$/.test(url)) return Response.json({ accountId: 'x', asOf: '2026-10-28', openingBalance: null, openingBalanceDate: null, totalIncome: null, totalExpense: null, totalTransferIn: null, totalTransferOut: null, balance: null, unavailableReason: 'OpeningBalanceNotConfigured' })
    if (/\/projection\?/.test(url)) return Response.json({ accountId: 'x', baseDate: '2026-10-28', through: '2026-10-31', realizedBalance: null, overdueIncome: null, overdueExpense: null, plannedIncome: null, plannedExpense: null, projectedBalance: null, unavailableReason: 'OpeningBalanceNotConfigured' })
    return Response.json([manual, integrated])
  }))
}

beforeEach(() => {
  vi.clearAllMocks()
  mockFetch()
  api.isPluggyIntegrationAvailable.mockResolvedValue(true)
  api.listLinks.mockResolvedValue([])
  api.listIntegrationConnections.mockResolvedValue([])
  api.listReview.mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 25, counts: { applied: 0, waiting: 0, needsReview: 0, covered: 0, ignored: 0 } })
  api.getLinkDetail.mockResolvedValue({
    link: { id: 'l1', connectionId: 'c1', origin: 'Pluggy', kind: 'Bank', financialAccountId: 'a2', creditCardId: null, displayName: 'Itaú · Conta corrente ••••6789', institutionName: 'Itaú', pluggyType: 'BANK',
      pluggySubtype: 'CHECKING_ACCOUNT', status: 'Active', importFrom: null, linkedAt: '2026-10-28T10:00:00Z', lastSyncedAt: '2026-10-28T11:30:00Z',
      observed: { balance: '1500.75', observedAt: null, overdraftContractedLimit: null, overdraftUsedLimit: null, creditLimit: null, availableCreditLimit: null }, postings: { applied: 0, waiting: 0, needsReview: 0, covered: 0, ignored: 0 } },
    reconciliation: { observedBalance: '1500.75', observedAt: null, calculatedBalance: null, calculatedAsOf: null, difference: null, calculatedUnavailableReason: 'OpeningBalanceNotConfigured', reviewCount: 0, waitingCount: 0,
      suggestedOpeningBalance: null, suggestedOpeningBalanceDate: null, suggestionUnavailableReason: 'NeverSynced', card: null, notes: [] },
  })
})
afterEach(() => { cleanup(); vi.unstubAllGlobals() })

describe('Accounts — origem Pluggy', () => {
  it('mostra a origem de cada conta e o painel de integração apenas nas contas integradas', async () => {
    render(<Accounts workspaceId="w1" members={[]} />)

    const manualItem = (await screen.findByText('Carteira', { selector: '.account__name' })).closest('li')!
    const pluggyItem = screen.getByText('Itaú corrente', { selector: '.account__name' }).closest('li')!
    expect(within(manualItem).getByText('Origem: Manual')).toBeTruthy()
    expect(within(manualItem).queryByLabelText(/Integração/)).toBeNull()
    expect(within(pluggyItem).getByText('Origem: Pluggy')).toBeTruthy()
    expect(await within(pluggyItem).findByLabelText(/Integração Itaú · Conta corrente/)).toBeTruthy()
    expect(within(pluggyItem).getByText(/Saldo informado pelo banco/)).toBeTruthy()
  })

  it('tabela F2: uma linha por conta com saldo do banco, saldo calculado, diferença e sincronização, dos mesmos dados do detalhe', async () => {
    api.getLinkDetail.mockResolvedValue({ ...(await api.getLinkDetail()), reconciliation: { ...(await api.getLinkDetail()).reconciliation,
      observedAt: '2026-10-28T11:30:00Z', calculatedBalance: '1400.75', calculatedAsOf: '2026-10-28', difference: '100.00', calculatedUnavailableReason: null } })
    const calls = api.getLinkDetail.mock.calls.length
    render(<Accounts workspaceId="w1" members={[]} />)
    const row = (await screen.findByText('Itaú corrente', { selector: '.account-table__name' })).closest('tr')!
    await waitFor(() => expect(within(row).getAllByRole('cell')[0].textContent).toMatch(/R\$\s1\.500,75em 28\/10\/2026 08:30/))
    const cells = within(row).getAllByRole('cell').map(cell => cell.textContent?.replace(/\s/g, ' '))
    expect(cells.slice(1, 3)).toEqual(['R$ 1.400,75', 'R$ 100,00'])
    expect(cells[4]).toBe('28/10/2026 08:30')
    expect(api.getLinkDetail.mock.calls.length - calls).toBe(1) // a tabela reaproveita o detalhe carregado, sem outra consulta
    const manualRow = screen.getByText('Carteira', { selector: '.account-table__name' }).closest('tr')!
    expect(within(manualRow).getAllByRole('cell')[0].textContent).toBe('—'); expect(within(manualRow).getAllByRole('cell')[4].textContent).toBe('Manual')
    // "Detalhes" abre a conciliação e as ações da conta.
    const detail = screen.getByText('Itaú corrente', { selector: '.account__name' }).closest('li')!.querySelector('details')!
    expect(detail.open).toBe(false)
    fireEvent.click(within(row).getByRole('button', { name: 'Detalhes de Itaú corrente' }))
    expect(detail.open).toBe(true)
  })

  it('no celular o resumo fica em cada conta, sem a tabela larga e sem outra consulta', async () => {
    vi.stubGlobal('matchMedia', (query: string) => ({ matches: query === '(max-width: 40rem)', media: query, addEventListener: () => {}, removeEventListener: () => {} }))
    render(<Accounts workspaceId="w1" members={[]} />)
    const summary = await screen.findByLabelText('Resumo de Itaú corrente')
    await waitFor(() => expect(summary.textContent).toMatch(/Saldo do bancoR\$\s1\.500,75/))
    expect(within(summary).getByText('Saldo calculado').nextSibling?.textContent).toBe('Indisponível')
    expect(within(screen.getByLabelText('Resumo de Carteira')).queryByText('Saldo do banco')).toBeNull()
    expect(screen.queryByRole('table')).toBeNull()
    expect(api.getLinkDetail).toHaveBeenCalledTimes(1)
  })

  it('a conciliação dos cartões e a recuperação não ficam em Contas: a tela só diz onde estão', async () => {
    render(<Accounts workspaceId="w1" members={[]} />)
    expect(await screen.findByText(/conciliação dos cartões com o banco: Automação → Conexões/)).toBeTruthy()
    expect(screen.queryByText(/Recuperação dos movimentos importados/)).toBeNull()
    expect(api.listLinks).not.toHaveBeenCalled(); expect(api.listReview).not.toHaveBeenCalled()
    expect(screen.queryByRole('heading', { name: 'Contas' })).toBeNull() // o título já está na barra superior
  })

  it('mostra que o saldo veio da referência bancária (sem saldo inicial manual) e a data a partir da qual o histórico existe', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
      if (/\/balance$/.test(url)) return Response.json({ accountId: 'x', asOf: '2026-10-28', openingBalance: '1507.75', openingBalanceDate: '2026-10-24', totalIncome: '0.00', totalExpense: '7.00', totalTransferIn: '0.00', totalTransferOut: '0.00', balance: '1500.75', unavailableReason: null, openingSource: 'BalanceAnchor' })
      if (/\/projection\?/.test(url)) return Response.json({ accountId: 'x', baseDate: '2026-10-28', through: '2026-10-31', realizedBalance: null, overdueIncome: null, overdueExpense: null, plannedIncome: null, plannedExpense: null, projectedBalance: null, unavailableReason: 'OpeningBalanceNotConfigured' })
      return Response.json([manual, integrated])
    }))
    render(<Accounts workspaceId="w1" members={[]} />)

    const item = (await screen.findByText('Carteira', { selector: '.account__name' })).closest('li')!
    expect((await within(item).findAllByText(/referência bancária/))[0]).toBeTruthy()
    expect(within(item).getAllByText(/Desde 24\/10\/2026/).length).toBeGreaterThan(0)
  })

  it('"Nova conta" oferece a origem Pluggy e abre o fluxo de seleção da conta do banco; manual continua disponível', async () => {
    render(<Accounts workspaceId="w1" members={[]} />)
    await screen.findByText('Carteira', { selector: '.account__name' })
    await screen.findAllByText('Origem: Pluggy')

    fireEvent.click(screen.getByRole('button', { name: 'Nova conta' }))
    const manualOrigin = await screen.findByRole('radio', { name: /Manual/ })
    expect((manualOrigin as HTMLInputElement).checked).toBe(true)
    expect(screen.getByLabelText('Nome')).toBeTruthy() // formulário manual preservado

    fireEvent.click(screen.getByRole('radio', { name: /Pluggy — integrar/ }))

    expect(await screen.findByText('Nova conta integrada (Pluggy)')).toBeTruthy()
    expect(screen.getByLabelText('Conexão (Item)')).toBeTruthy()
    expect(screen.queryByLabelText('Nome')).toBeNull()
  })

  it('sem integração habilitada não há escolha de origem: só o cadastro manual', async () => {
    api.isPluggyIntegrationAvailable.mockResolvedValue(false)
    render(<Accounts workspaceId="w1" members={[]} />)
    await screen.findByText('Carteira', { selector: '.account__name' })

    fireEvent.click(screen.getByRole('button', { name: 'Nova conta' }))

    expect(await screen.findByLabelText('Nome')).toBeTruthy()
    expect(screen.queryByRole('radio', { name: /Pluggy/ })).toBeNull()
  })
})
