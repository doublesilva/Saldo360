import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiRequestError } from '../api/apiErrors'
import type { FinancialDebt } from '../api/debts'
import type { TrackingSuggestion } from '../api/debtTracking'
import { FinancialDebts } from './FinancialDebts'

const debts = vi.hoisted(() => ({
  listDebts: vi.fn(), listInstallments: vi.fn(), listPayments: vi.fn(), createDebt: vi.fn(), updateDebt: vi.fn(), createPayment: vi.fn(),
  cancelPayment: vi.fn(), createInstallment: vi.fn(), changeDebt: vi.fn(), archiveDebt: vi.fn(),
}))
const tracking = vi.hoisted(() => ({ listTrackingSuggestions: vi.fn(), trackRecurrence: vi.fn(), updateTrackedDebt: vi.fn() }))
vi.mock('../api/debts', () => debts)
vi.mock('../api/debtTracking', () => tracking)

const suggestion: TrackingSuggestion = { recurrenceId: 'rec-1', description: 'Carro sintético', accountId: 'a', accountName: 'Conta A', categoryPath: 'Financiamento', amount: '400.00', isEstimated: false, occurrenceCount: 48 }
const debt: FinancialDebt = {
  id: 'debt-1', workspaceId: 'w', name: 'Carro sintético', description: 'Nota', debtType: 'VehicleFinancing', lenderName: 'Credora', responsibleAccountId: 'a', originalPrincipal: '15000.00',
  outstandingPrincipal: null, outstandingBalance: '9000.00', balanceReferenceDate: '2026-12-01', contractDate: '2026-01-20', firstDueDate: null, installmentCount: 48, paidInstallmentCount: 11,
  installmentAmount: '400.00', interestRate: '1.25', interestRatePeriod: 'Monthly', amortizationMethod: null, status: 'Active', currency: 'BRL', createdAt: '', updatedAt: '', archivedAt: null,
  tracking: { recurrenceId: 'rec-1', recurrenceDescription: 'Carro no banco', recurrenceStatus: 'Active', countDate: '2026-12-15', paidSince: 1, remainingInstallments: 37 },
}
const fill = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
const openForm = async () => {
  render(<FinancialDebts workspaceId="w" />)
  fireEvent.click(await screen.findByRole('button', { name: 'Acompanhar Carro sintético como dívida' }))
}
const openDebt = async () => {
  render(<FinancialDebts workspaceId="w" />)
  fireEvent.click(await screen.findByRole('button', { name: 'Carro sintético' }))
  return screen.getByRole('article')
}

describe('Dívida que acompanha uma recorrência', () => {
  afterEach(() => cleanup())
  beforeEach(() => {
    vi.clearAllMocks()
    debts.listDebts.mockResolvedValue([])
    debts.changeDebt.mockResolvedValue(debt)
    debts.archiveDebt.mockResolvedValue(undefined)
    tracking.listTrackingSuggestions.mockResolvedValue([suggestion])
    tracking.trackRecurrence.mockResolvedValue(debt)
    tracking.updateTrackedDebt.mockResolvedValue(debt)
  })

  it('sugere a recorrência e envia só o contrato, com os valores em texto decimal', async () => {
    await openForm()
    expect((screen.getByLabelText('Nome') as HTMLInputElement).value).toBe('Carro sintético')
    expect((screen.getByLabelText('Total de parcelas') as HTMLInputElement).value).toBe('48')
    fill('Tipo', 'VehicleFinancing'); fill('Valor do contrato', '15.000,00'); fill('Data do contrato', '2026-01-20'); fill('Parcelas pagas até hoje', '10')
    fill('Taxa de juros em % (opcional)', '1,25')
    debts.listDebts.mockResolvedValue([debt])
    tracking.listTrackingSuggestions.mockResolvedValue([])
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))

    expect(await screen.findByText('11 de 48 parcelas pagas')).toBeTruthy()
    expect(tracking.trackRecurrence).toHaveBeenCalledExactlyOnceWith('w', 'rec-1', {
      name: 'Carro sintético', description: null, debtType: 'VehicleFinancing', lenderName: null, originalPrincipal: '15000.00', outstandingBalance: null, balanceReferenceDate: null,
      contractDate: '2026-01-20', installmentCount: 48, paidInstallmentCount: 10, interestRate: '1.25', interestRatePeriod: 'Monthly',
    })
    await waitFor(() => expect(screen.queryByText(/parece ser um financiamento/)).toBeNull())
    expect(debts.listInstallments).not.toHaveBeenCalled()
  })

  it('explica o que falta e a recusa do servidor sem perder o que foi digitado', async () => {
    await openForm()
    fill('Tipo', 'Other'); fill('Valor do contrato', '15000'); fill('Data do contrato', '2026-01-20'); fill('Parcelas pagas até hoje', '49')
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(screen.getByRole('alert').textContent).toContain('não podem passar do total')
    fill('Parcelas pagas até hoje', '10'); fill('Saldo devedor (opcional)', '9.000,00')
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(screen.getByRole('alert').textContent).toContain('Informe a data do saldo devedor.')
    expect(tracking.trackRecurrence).not.toHaveBeenCalled()

    fill('Data do saldo', '2026-12-01')
    tracking.trackRecurrence.mockRejectedValue(new ApiRequestError('Esta recorrência já é acompanhada por uma dívida.', 'conflict', { status: 409 }))
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('já é acompanhada'))
    expect((screen.getByLabelText('Parcelas pagas até hoje') as HTMLInputElement).value).toBe('10')
  })

  it('mostra o andamento e não oferece parcela nem pagamento próprios', async () => {
    debts.listDebts.mockResolvedValue([debt])
    const article = await openDebt()
    expect(article.textContent).toContain('11 de 48 parcelas pagas · faltam 37')
    expect(article.textContent).toContain('Inclui 1 parcela com baixa depois de 15/12/2026.')
    expect(article.textContent).toContain('informado para 01/12/2026')
    expect(within(article).getAllByRole('button').map(b => b.textContent)).toEqual(['Editar contrato', 'Marcar como quitada', 'Deixar de acompanhar'])
    expect(debts.listInstallments).not.toHaveBeenCalled()
  })

  it('edita o contrato a partir da contagem atual', async () => {
    debts.listDebts.mockResolvedValue([debt])
    fireEvent.click(within(await openDebt()).getByRole('button', { name: 'Editar contrato' }))
    expect((screen.getByLabelText('Parcelas pagas até hoje') as HTMLInputElement).value).toBe('11')
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    await waitFor(() => expect(tracking.updateTrackedDebt).toHaveBeenCalledTimes(1))
    expect(tracking.updateTrackedDebt.mock.calls[0][2]).toMatchObject({ description: 'Nota', paidInstallmentCount: 11, originalPrincipal: '15000.00', outstandingBalance: '9000.00', interestRate: '1.25' })
  })

  it('só deixa de acompanhar depois de confirmar', async () => {
    debts.listDebts.mockResolvedValue([debt])
    const article = await openDebt()
    fireEvent.click(within(article).getByRole('button', { name: 'Deixar de acompanhar' }))
    expect(debts.archiveDebt).not.toHaveBeenCalled()
    fireEvent.click(within(within(article).getByRole('group', { name: 'Confirmar' })).getByRole('button', { name: 'Deixar de acompanhar' }))
    await waitFor(() => expect(debts.archiveDebt).toHaveBeenCalledExactlyOnceWith('w', 'debt-1'))
    await waitFor(() => expect(screen.queryByRole('article')).toBeNull())
  })

  it('avisa quando a recorrência acabou antes da dívida', async () => {
    debts.listDebts.mockResolvedValue([{ ...debt, tracking: { ...debt.tracking!, recurrenceStatus: 'Ended' } }])
    expect((await openDebt()).textContent).toContain('não está mais ativa')
  })
})
