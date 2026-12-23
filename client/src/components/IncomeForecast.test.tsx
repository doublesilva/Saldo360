import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { IncomeForecastSettings, IntegratedMonth } from '../api/monthlyPlan'
import { IncomeForecastEditor } from './IncomeForecastEditor'
import { integratedNote, integratedRows } from './integratedRows'

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

const json = (value: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } }))
const text = (element: Element | null) => (element?.textContent ?? '').replace(/[  ]/g, ' ')

const month = (competence: string, over: Partial<IntegratedMonth> = {}): IntegratedMonth => ({
  competence, periodKind: 'Future',
  income: { source: 'Forecast', workedCompetence: '2026-10', businessDays: 21, billableDays: 21, hoursPerDay: '8', hourlyRate: '100.00', expectedGross: '16800.00', paymentDate: '2026-11-10', realizedIncome: '0.00', adjusted: false },
  pj: { opening: '500.00', pendingIncome: '16800.00', pendingExpense: '2260.00', taxReserve: '1848.00', taxObligationRegistered: false, operationalReserve: '0.00', closing: '15040.00', available: '13192.00', suggestedTransfer: '13192.00' },
  transfers: { plannedPjToPf: '3000.00', realizedPjToPf: '0.00' },
  pf: { opening: '-13811.51', closing: '-14000.00', entries: '0.00', exits: '3177.78', result: '-3177.78', fixedPending: '3177.78', cardsOutstanding: '0.00', otherPending: '0.00', transfersIn: '3000.00' },
  overdraft: { limit: '16100.00', usedStart: '13811.51', usedEnd: '14000.00', available: '2100.00', excess: '0.00', recovery: '-188.49', target: '1000.00', targetState: 'Provisional', achievementPercent: '-18.8' },
  cards: { applicable: true, state: 'Complete', plannedState: 'Defined', target: '5000.00', targetSource: 'BudgetTarget', targetPartial: false, confirmed: '1000.00', pendingKnown: '2300.00', estimated: '0.00', projected: '3300.00',
    remaining: '1700.00', excessProjected: '0.00', excessConfirmed: '0.00', confirmedPercent: '20.0', projectedPercent: '66.0', financeCharges: '0.00', cards: [], payerAccountIds: [], reasons: [] },
  complete: false, quality: ['NoCardsRegistered'],
  ...over,
})
const value = (from: IntegratedMonth, label: string) => { const row = integratedRows.find(item => `${item.group} · ${item.label}` === label); if (!row) throw new Error(label); return row.cell(from).replace(/[\u00a0\u202f]/g, ' ') }

describe('composição das contas PJ e PF no mês', () => {
  it('apresenta receita PJ, disponibilidade, repasse, conta PF e cheque especial vindos do backend', () => {
    const m = month('2026-11')
    expect(value(m, 'Receita PJ · Receita esperada (bruta)')).toBe('R$ 16.800,00')
    expect(value(m, 'Receita PJ · Dias faturáveis')).toBe('21 de 21 úteis')
    expect(value(m, 'Receita PJ · Recebimento previsto')).toBe('10/11/2026')
    expect(value(m, 'Disponibilidade PJ · Reserva de tributos')).toBe('R$ 1.848,00')
    expect(value(m, 'Disponibilidade PJ · Disponível para repasse')).toBe('R$ 13.192,00')
    expect(value(m, 'Disponibilidade PJ · Repasse sugerido (não cadastrado)')).toBe('R$ 13.192,00')
    expect(value(m, 'Transferências PJ → PF · Prevista')).toBe('R$ 3.000,00')
    expect(value(m, 'Conta PF · Saldo final projetado')).toBe('-R$ 14.000,00')
    expect(value(m, 'Cheque especial · Recuperação no mês')).toBe('-R$ 188,49')
    expect(value(m, 'Cheque especial · Meta')).toContain('Meta provisória (calculada, não gravada)')
    expect(value(m, 'Qualidade · Cobertura da projeção')).toBe('Parcial')
  })

  it('tributo pago sai da reserva de 11% e aparece junto dela', () => {
    const paid = month('2026-11', { complete: true, quality: [], pj: { ...month('2026-11').pj, taxObligationRegistered: true, taxReserve: '2112.00', taxPaid: '1990.31', taxRemaining: '121.69' } })
    expect(value(paid, 'Disponibilidade PJ · Reserva de tributos')).toBe('R$ 2.112,00 (pago/cadastrado R$ 1.990,31)')
    expect(value(paid, 'Qualidade · Cobertura da projeção')).toBe('Completa')
  })

  it('meta única de cartões: separa realizado, parcelas futuras, projetado, saldo da meta e excesso', () => {
    const m = month('2026-11'); const over = month('2026-12', { cards: { ...m.cards, target: '2000.00', projected: '3300.00', remaining: '0.00', excessProjected: '1300.00' } })
    expect(value(m, 'Meta de cartões · Meta mensal (todos os cartões)')).toBe('R$ 5.000,00')
    expect(value(m, 'Meta de cartões · Consumo realizado (confirmado)')).toBe('R$ 1.000,00')
    expect(value(m, 'Meta de cartões · Parcelas e compras futuras comprometidas')).toBe('R$ 2.300,00')
    expect(value(m, 'Meta de cartões · Consumo projetado')).toBe('R$ 3.300,00')
    expect(value(m, 'Meta de cartões · Saldo disponível da meta')).toBe('R$ 1.700,00')
    expect(value(over, 'Meta de cartões · Acima da meta')).toBe('R$ 1.300,00')
    expect(integratedNote).toContain('não é fatura prevista nem débito')
  })

  it('sem cartões vinculados o consumo não vira R$ 0,00 nem cobertura completa', () => {
    const none = month('2026-11', { cards: { ...month('2026-11').cards, applicable: false, state: 'Unavailable', confirmed: '0.00', pendingKnown: '0.00', estimated: '0.00', projected: '0.00', remaining: null, excessProjected: null, reasons: ['NoCardsRegistered'] } })
    expect(value(none, 'Meta de cartões · Consumo projetado')).toBe('Sem cartões vinculados')
    expect(value(none, 'Meta de cartões · Meta mensal (todos os cartões)')).toBe('R$ 5.000,00')
    expect(value(none, 'Qualidade · Cobertura da projeção')).toBe('Parcial')
  })
})

const settings = (over: Partial<IncomeForecastSettings> = {}): IncomeForecastSettings => ({
  exists: true, isActive: false, accountId: 'pj', accountName: 'Itaú PJ', hourlyRate: '100.00', hoursPerDay: '8', paymentDay: 10, paymentOffsetMonths: 1, taxReservePercent: '11.00', operationalReserve: '0.00',
  months: [{ workedCompetence: '2026-10', paymentDate: '2026-11-10', businessDays: 21, billableDays: 21, grossAmount: '16800.00', taxReserve: '1848.00', status: 'Forecast', realizedAmount: '0.00', daysAdjusted: false, amountAdjusted: false, dateAdjusted: false }],
  accounts: [{ id: 'pj', name: 'Itaú PJ', scope: 'PJ' }, { id: 'pf', name: 'Itaú PF', scope: 'PF' }], ...over,
})

const stubApi = (initial: IncomeForecastSettings, onWrite?: (method: string, path: string, body: unknown) => IncomeForecastSettings) => {
  const fetchMock = vi.fn((input: string, init: RequestInit = {}) => {
    const url = new URL(String(input), 'http://x'); const method = init.method ?? 'GET'
    if (url.pathname === '/auth/csrf') return json({ token: 'csrf' })
    if (method === 'GET') return json(initial)
    return json(onWrite?.(method, url.pathname, init.body ? JSON.parse(String(init.body)) : undefined) ?? initial)
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}
const writes = (fetchMock: ReturnType<typeof stubApi>) => fetchMock.mock.calls.filter(([, init]) => (init as RequestInit | undefined)?.method && (init as RequestInit).method !== 'GET')

const openEditor = async (onChanged = vi.fn()) => {
  render(<IncomeForecastEditor workspaceId="w" from="2026-11" onChanged={onChanged} />)
  const details = document.querySelector('details') as HTMLDetailsElement
  details.open = true
  fireEvent(details, new Event('toggle'))
  await screen.findByLabelText('Valor por hora (R$)')
  return onChanged
}

describe('IncomeForecastEditor', () => {
  it('só carrega ao abrir: fechado, não faz nenhuma chamada', () => {
    const fetchMock = stubApi(settings())
    render(<IncomeForecastEditor workspaceId="w" from="2026-11" onChanged={vi.fn()} />)
    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('rascunho inicial avisa que nada foi salvo; aprovar e salvar envia os parâmetros ao backend e recarrega a projeção', async () => {
    const draft = settings({ exists: false, months: [] })
    const fetchMock = stubApi(draft, () => settings({ isActive: true }))
    const onChanged = await openEditor()
    expect(text(screen.getByText(/Valores iniciais sugeridos/))).toContain('nada entra na projeção')

    fireEvent.click(screen.getByLabelText(/Aprovar esta previsão/))
    fireEvent.click(screen.getByRole('button', { name: 'Salvar previsão' }))

    await waitFor(() => expect(onChanged).toHaveBeenCalled())
    const [call] = writes(fetchMock)
    expect(String(call[0])).toContain('/monthly-plan/income-forecast')
    expect((call[1] as RequestInit).method).toBe('PUT')
    expect(JSON.parse(String((call[1] as RequestInit).body))).toEqual({ accountId: 'pj', hourlyRate: '100.00', hoursPerDay: '8', paymentDay: 10, paymentOffsetMonths: 1, taxReservePercent: '11.00', operationalReserve: '0.00', isActive: true })
  })

  it('ajustar dias, descartar e restaurar chamam o backend e preservam os ajustes já existentes', async () => {
    const adjusted = settings({ months: [{ workedCompetence: '2026-10', paymentDate: '2026-11-15', businessDays: 21, billableDays: 21, grossAmount: '9999.90', taxReserve: '1099.99', status: 'Forecast', realizedAmount: '0.00', daysAdjusted: false, amountAdjusted: true, dateAdjusted: true }] })
    const fetchMock = stubApi(adjusted)
    await openEditor()

    fireEvent.change(screen.getByLabelText(/Dias faturáveis de/), { target: { value: '10' } })
    fireEvent.click(screen.getByRole('button', { name: 'Aplicar dias' }))
    await waitFor(() => expect(writes(fetchMock)).toHaveLength(1))
    expect(JSON.parse(String((writes(fetchMock)[0][1] as RequestInit).body))).toEqual({ billableDays: 10, expectedAmount: '9999.90', paymentDate: '2026-11-15', isDismissed: false })

    fireEvent.click(screen.getByRole('button', { name: 'Descartar' }))
    await waitFor(() => expect(writes(fetchMock)).toHaveLength(2))
    expect(JSON.parse(String((writes(fetchMock)[1][1] as RequestInit).body))).toMatchObject({ isDismissed: true, expectedAmount: '9999.90' })

    fireEvent.click(screen.getByRole('button', { name: 'Restaurar cálculo' }))
    await waitFor(() => expect(writes(fetchMock)).toHaveLength(3))
    expect((writes(fetchMock)[2][1] as RequestInit).method).toBe('DELETE')
  })

  it('erro de validação do backend aparece sem fechar o formulário', async () => {
    const fetchMock = vi.fn((input: string, init: RequestInit = {}) => {
      const url = new URL(String(input), 'http://x')
      if (url.pathname === '/auth/csrf') return json({ token: 'csrf' })
      if ((init.method ?? 'GET') === 'GET') return json(settings())
      return json({ title: 'Um ou mais erros de validação.', errors: { hourlyRate: ['Informe o valor por hora, maior que zero.'] } }, 400)
    })
    vi.stubGlobal('fetch', fetchMock)
    await openEditor()
    fireEvent.click(screen.getByRole('button', { name: 'Salvar previsão' }))
    expect(await screen.findByRole('alert')).toBeTruthy()
    expect(screen.getByLabelText('Valor por hora (R$)')).toBeTruthy()
  })
})
