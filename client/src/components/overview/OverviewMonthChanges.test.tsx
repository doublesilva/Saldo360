import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { MonthChange, MonthChanges } from '../../api/monthChanges'
import { IndicatorItemsScope } from './IndicatorItems'
import { OverviewMonthChanges } from './OverviewMonthChanges'

const api = vi.hoisted(() => ({ getMonthChanges: vi.fn() }))
vi.mock('../../api/monthChanges', () => api)
const items = vi.hoisted(() => ({ getCompositionItems: vi.fn() }))
vi.mock('../../api/overview', async importOriginal => ({ ...await importOriginal<object>(), ...items }))

const change = (over: Partial<MonthChange> = {}): MonthChange => ({
  kind: 'Expense', categoryId: 'food', name: 'Alimentação', previous: '1180.00', current: '1500.00', difference: '320.00',
  cause: { code: 'NewEntry', description: 'Mercado Exemplo', previous: '0.00', current: '280.00', previousCount: 0, currentCount: 1 }, ...over,
})
const result = (over: Partial<MonthChanges> = {}): MonthChanges => ({
  state: 'Complete', competence: '2026-12', previousCompetence: '2026-11', from: '2026-12-01', through: '2026-12-23', previousFrom: '2026-11-01', previousThrough: '2026-11-23', wholeMonths: false,
  changes: [change()], dateShifts: [], reasons: [], ...over,
})
const navigate = vi.fn()
const show = (props: { compact?: boolean; ready?: boolean } = {}) => render(<OverviewMonthChanges workspaceId="w" competence="2026-12" scope={{ kind: 'primary' }} accountId="acc"
  refreshKey={0} ready={props.ready ?? true} compact={props.compact ?? false} onNavigate={navigate} />)
const text = () => document.body.textContent!.replace(/\u00a0/g, ' ')

describe('O que mudou', () => {
  beforeEach(() => { vi.clearAllMocks(); api.getMonthChanges.mockResolvedValue(result()) })
  afterEach(() => cleanup())

  it('diz a variação, o período comparado e a causa, e leva aos lançamentos dos dois meses', async () => {
    show()
    expect(await screen.findByText(/^Alimentação: R\$\s320,00 a mais$/)).toBeTruthy()
    expect(text()).toContain('01/12 a 23/12 comparado com 01/11 a 23/11')
    expect(text()).toContain('De R$ 1.180,00 para R$ 1.500,00. Maior motivo: Mercado Exemplo, R$ 280,00. Não houve em novembro.')
    fireEvent.click(screen.getByRole('button', { name: 'Ver lançamentos de Alimentação em dezembro' }))
    fireEvent.click(screen.getByRole('button', { name: 'Ver lançamentos de Alimentação em novembro' }))
    expect(navigate.mock.calls).toEqual([
      ['transactions', { transactions: { from: '2026-12-01', to: '2026-12-31', accountId: 'acc', type: 'Expense', categoryId: 'food' } }],
      ['transactions', { transactions: { from: '2026-11-01', to: '2026-11-30', accountId: 'acc', type: 'Expense', categoryId: 'food' } }],
    ])
  })

  it('em Receitas abre os itens dos dois meses, com o repasse, sem sair da tela', async () => {
    items.getCompositionItems.mockResolvedValue({ state: 'Complete', competence: '2026-11', code: 'IncomeRealized', total: '2000.00', official: '2000.00', reasons: [],
      items: [{ key: 'Transfer:1', date: '2026-11-10', description: 'Pix enviado', category: null, account: 'Conta PJ', amount: '2000.00', kind: 'PjRepasse', estimated: false }] })
    api.getMonthChanges.mockResolvedValue(result({ changes: [change({ kind: 'Income', categoryId: null, name: 'Receitas' })] }))
    render(<IndicatorItemsScope workspaceId="w" competence="2026-12" scope={{ kind: 'primary' }} consolidated={false}><OverviewMonthChanges workspaceId="w" competence="2026-12" scope={{ kind: 'primary' }}
      accountId="acc" refreshKey={0} ready compact={false} onNavigate={navigate} /></IndicatorItemsScope>)
    expect((await screen.findByRole('button', { name: 'Ver itens de receitas de dezembro' })).textContent).toBe('Ver receitas ›')
    fireEvent.click(screen.getByRole('button', { name: 'Ver itens de receitas de novembro' }))
    const dialog = await screen.findByRole('dialog', { name: 'Receitas de novembro' })
    await waitFor(() => expect(dialog.textContent).toContain('Repasse da PJ'))
    expect(dialog.textContent).toContain('Lista do mês inteiro; a comparação considera até 23/11.')
    expect(items.getCompositionItems.mock.calls[0].slice(0, 4)).toEqual(['w', '2026-11', { kind: 'primary' }, 'IncomeRealized'])
    expect(navigate).not.toHaveBeenCalled()
  })

  it.each([
    ['FixedAmount', 'Conta fixa Aluguel: de R$ 1.000,00 para R$ 1.200,00.'],
    ['MissingEntry', 'Maior motivo: Aluguel, R$ 1.000,00 em novembro e nada neste período.'],
    ['EntryAmount', 'Maior motivo: Aluguel, de R$ 1.000,00 para R$ 1.200,00.'],
    ['EntryCount', '4 lançamentos; em novembro, 1.'],
    ['Spread', 'nenhum gasto explica sozinho'],
    ['CodigoNovo', 'nenhum gasto explica sozinho'],
  ])('explica a causa %s', async (code, expected) => {
    api.getMonthChanges.mockResolvedValue(result({ changes: [change({ cause: { code, description: 'Aluguel', previous: '1000.00', current: '1200.00', previousCount: 1, currentCount: 4 } })] }))
    show()
    await screen.findByText(/^Alimentação/)
    expect(text()).toContain(expected)
  })

  it('separa o que só mudou de data e avisa que a comparação é parcial', async () => {
    api.getMonthChanges.mockResolvedValue(result({
      state: 'Partial', reasons: ['Uncategorized', 'EstimatedCompetence'], wholeMonths: true,
      changes: [change({ kind: 'Uncategorized', categoryId: null, name: 'Sem categoria', difference: '-90.00' })],
      dateShifts: [
        { type: 'Expense', description: 'Aluguel', amount: '1000.00', side: 'Previous', otherDate: null },
        { type: 'Expense', description: 'Escola', amount: '800.00', side: 'Current', otherDate: '2026-11-28' },
        { type: 'Income', description: 'Salário', amount: '500.00', side: 'Previous', otherDate: '2027-01-02' },
      ],
    }))
    show()
    await screen.findByText(/^Sem categoria: R\$\s90,00 a menos$/)
    expect(text()).toContain('dezembro inteiro comparado com novembro inteiro')
    expect(text()).toContain('Aluguel (R$ 1.000,00): ainda não saiu neste mês.')
    expect(text()).toContain('Escola (R$ 800,00): o de novembro foi pago em 28/11.')
    expect(text()).toContain('Salário (R$ 500,00): o de dezembro foi recebido em 02/01.')
    expect(text()).toContain('Comparação parcial: há gastos sem categoria; há compras de cartão com a fatura estimada.')
    fireEvent.click(screen.getByRole('button', { name: 'Classificar gastos ›' }))
    expect(navigate).toHaveBeenCalledExactlyOnceWith('automation', { automationTab: 'automations', review: { kind: 'category', from: '2026-12-01', to: '2026-12-31' } })
  })

  it('diz quando nada mudou e quando não há mês anterior', async () => {
    api.getMonthChanges.mockResolvedValue(result({ changes: [] }))
    show()
    expect(await screen.findByText(/^Nada relevante mudou/)).toBeTruthy()
    cleanup()
    api.getMonthChanges.mockResolvedValue(result({ state: 'Unavailable', changes: [], reasons: ['NoPreviousData'] }))
    show()
    expect(await screen.findByText('Não há lançamentos em novembro para comparar.')).toBeTruthy()
  })

  it('no celular fica recolhido com a maior variação', async () => {
    show({ compact: true })
    expect(await screen.findByText(/^Alimentação: R\$\s320,00 a mais$/, { selector: '.ov-changes__top' })).toBeTruthy()
    expect(document.querySelector('details')!.open).toBe(false)
  })

  it('espera a Visão Geral e deixa tentar de novo quando falha', async () => {
    const view = show({ ready: false })
    expect(api.getMonthChanges).not.toHaveBeenCalled()
    view.unmount()
    api.getMonthChanges.mockRejectedValueOnce(new Error('falha'))
    show()
    fireEvent.click(await screen.findByRole('button', { name: 'Tentar novamente' }))
    await waitFor(() => expect(text()).toContain('Alimentação: R$ 320,00 a mais'))
  })
})
