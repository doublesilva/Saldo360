import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Independence, NetWorth as NetWorthData, NetWorthLine, NetWorthMonth } from '../../api/netWorth'
import { GoalsHub } from '../GoalsHub'

vi.mock('../FinancialGoals', () => ({ FinancialGoals: () => <p>Lista de objetivos</p> }))
vi.mock('../../api/csrf', () => ({ CSRF_HEADER: 'X-CSRF', getCsrfToken: async () => 'token' }))

const line = (over: Partial<NetWorthLine>): NetWorthLine => ({ kind: 'Account', name: 'Conta PF', amount: '1000.00', referenceDate: '2026-10-15', origin: 'Entries', scope: 'PF', isOld: false, assetId: null, ...over })
const month = (over: Partial<NetWorthMonth> = {}): NetWorthMonth => ({
  competence: '2026-10', referenceDate: '2026-10-15', isCurrent: true, state: 'Partial', assets: '31000.00', liabilities: '4300.00', net: '26700.00',
  assetLines: [line({}), line({ kind: 'Vehicle', name: 'Carro', amount: '30000.00', referenceDate: '2025-08-01', origin: 'Informed', scope: null, isOld: true, assetId: 'a1' })],
  liabilityLines: [line({ kind: 'Card', name: 'Cartão A', amount: '300.00', origin: 'Invoices' }), line({ kind: 'Debt', name: 'Empréstimo', amount: '4000.00', referenceDate: null, origin: 'Informed', scope: null })],
  gaps: [{ reason: 'AssetWithoutDebt', name: 'Carro' }], ...over,
})
const asset = { id: 'a1', name: 'Carro', type: 'Vehicle' as const, isPaidOff: false, valuations: [{ id: 'v2', referenceDate: '2025-08-01', amount: '30000.00' }, { id: 'v1', referenceDate: '2025-01-01', amount: '32000.00' }] }
const full: NetWorthData = { asOf: '2026-10-15', state: 'Partial', current: month(), history: [month({ competence: '2026-09', referenceDate: '2026-09-30', isCurrent: false, state: 'Complete', net: '25000.00', gaps: [] })], assets: [asset] }
const empty: NetWorthData = { asOf: '2026-10-15', state: 'Unavailable', current: null, history: [], assets: [] }

const free: Independence = { asOf: '2026-10-15', from: '2026-07', through: '2026-09', essentialAverage: '2000.00',
  income: { state: 'Partial', monthlyAverage: '900.00', coveragePercent: '45.0', monthlyGap: '1100.00', months: [{ competence: '2026-07', total: '900.00' }], sources: [{ name: 'Aluguel recebido', total: '2700.00' }], reasons: ['UncategorizedIncome'] },
  runway: { state: 'Complete', available: '5000.00', months: '2.5', reasons: [] } }

const noBase: Independence = { ...free, essentialAverage: null,
  income: { state: 'Unavailable', monthlyAverage: null, coveragePercent: null, monthlyGap: null, months: [], sources: [], reasons: ['NoIndependentCategories'] },
  runway: { state: 'Unavailable', available: null, months: null, reasons: ['NoPersonalAccount'] } }

let data: NetWorthData
let independence: Independence | null
let calls: { method: string; url: string; body: unknown }[]
let writeStatus: number
beforeEach(() => {
  data = full; independence = free; calls = []; writeStatus = 200
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET'
    calls.push({ method, url, body: init?.body ? JSON.parse(String(init.body)) : undefined })
    if (url.endsWith('/independence')) return independence ? Response.json(independence) : new Response('{}', { status: 500, headers: { 'Content-Type': 'application/json' } })
    const failed = method !== 'GET' && writeStatus !== 200
    return new Response(JSON.stringify(method === 'GET' ? data : failed ? { title: 'Avaliação já salva por outra tela.' } : { id: 'a1' }), { status: method === 'GET' ? 200 : writeStatus, headers: { 'Content-Type': 'application/json' } })
  }))
})
afterEach(() => { cleanup(); vi.unstubAllGlobals() })

const onRegisterDebt = vi.fn()
const onSelectTab = vi.fn()
const onChoose = vi.fn()
const show = async (tab: 'goals' | 'netWorth' = 'netWorth') => { await act(async () => { render(<GoalsHub workspaceId="w" tab={tab} onSelectTab={onSelectTab} onRegisterDebt={onRegisterDebt} onChooseEssentials={onChoose} />) }) }
const click = async (name: string | RegExp) => { await act(async () => { fireEvent.click(screen.getByRole('button', { name })) }) }
const fill = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
const writes = () => calls.filter(call => call.method !== 'GET').map(({ method, url, body }) => [method, url.replace('/api/financial-workspaces/w/net-worth', ''), body])
const text = (element: Element | null) => element?.textContent?.replace(/\s/g, ' ')

describe('FINUX-66: patrimônio líquido', () => {
  it('fica numa aba de Objetivos e só é lido quando ela abre', async () => {
    await show('goals')
    expect(screen.getByText('Lista de objetivos')).toBeTruthy()
    expect(calls).toEqual([])
    fireEvent.click(screen.getByRole('tab', { name: 'Patrimônio' }))
    expect(onSelectTab).toHaveBeenCalledWith('netWorth')
  })

  it('mostra o total do servidor, a data e a origem de cada linha e o que falta', async () => {
    await show()
    expect(text(document.querySelector('.net-worth__amount'))).toBe('R$ 26.700,00Parcial')
    const owned = text(screen.getByRole('region', { name: 'O que você tem' }))
    expect(owned).toContain('Conta PFConta · Calculado pelos lançamentos · 15/10/2026R$ 1.000,00')
    expect(owned).toContain('Veículo · Informado por você · 01/08/2025Avaliação com mais de 12 mesesR$ 30.000,00')
    const owed = text(screen.getByRole('region', { name: 'O que você deve' }))
    expect(owed).toContain('Cartão · Calculado pelas faturas e parcelas · 15/10/2026R$ 300,00')
    expect(owed).toContain('Dívida · Informado por você · sem data informada')
    expect(screen.getByText(/Se ainda há financiamento, cadastre a dívida/)).toBeTruthy()
    await click('Abrir Dívidas')
    expect(onRegisterDebt).toHaveBeenCalled()
  })

  it('liberdade financeira: mostra cobertura, meses, base e premissas do servidor', async () => {
    await show()
    const income = text(screen.getByRole('region', { name: 'Essenciais pagas sem o seu trabalho' }))
    expect(income).toContain('45,0%Parcial')
    expect(income).toContain('Renda independente: R$ 900,00 por mês.')
    expect(income).toContain('Faltam R$ 1.100,00 por mês')
    expect(income).toContain('Há entradas sem categoria no período')
    const runway = text(screen.getByRole('region', { name: 'Tempo que o seu dinheiro pagaria as essenciais' }))
    expect(runway).toContain('2,5 meses')
    expect(runway).toContain('em 15/10/2026: R$ 5.000,00')
    expect(screen.getByText(/Julho de 2026 a Setembro de 2026/i)).toBeTruthy()
    await click('Escolher as categorias que contam')
    expect(onChoose).toHaveBeenCalled()
  })

  it('liberdade financeira: sem base fica Indisponível com o motivo, e saldo negativo é dito', async () => {
    independence = { ...noBase, runway: { ...noBase.runway, available: '-300.00', reasons: ['NoEssentialCategories'] } }
    await show()
    expect(text(screen.getByRole('region', { name: 'Essenciais pagas sem o seu trabalho' }))).toContain('IndisponívelMarque em Categorias quais receitas')
    const runway = text(screen.getByRole('region', { name: 'Tempo que o seu dinheiro pagaria as essenciais' }))
    expect(runway).toContain('IndisponívelMarque em Categorias quais despesas são essenciais.')
    expect(runway).toContain('o limite do cheque especial não conta')
  })

  it('liberdade financeira: a falha dela não esconde o patrimônio', async () => {
    independence = null
    await show()
    expect(screen.getByText('Não foi possível carregar estes indicadores agora.')).toBeTruthy()
    expect(text(document.querySelector('.net-worth__amount'))).toBe('R$ 26.700,00Parcial')
  })

  it('separa o mês em andamento dos meses guardados', async () => {
    await show()
    const months = [...document.querySelectorAll('.net-worth__months summary')].map(text)
    expect(months).toEqual(['Outubro de 2026 (em andamento) · ParcialR$ 26.700,00', 'Setembro de 2026R$ 25.000,00'])
  })

  it('sem base diz "Indisponível" e não mostra zero', async () => {
    independence = noBase; data = empty
    await show()
    expect(text(document.querySelector('.net-worth__amount'))).toBe('Indisponível')
    expect(document.body.textContent).not.toContain('R$')
    expect(screen.getByText('Nenhum mês guardado ainda.')).toBeTruthy()
  })

  it('cadastra um bem com valor e data; "quitado" só vale para imóvel e veículo', async () => {
    data = empty
    await show()
    await click('Cadastrar bem')
    const panel = within(screen.getByRole('dialog', { name: 'Novo bem' }))
    fill('Nome', 'Fundo'); fill('Quanto vale', '1.500,50'); fill('Data da avaliação', '2026-10-01')
    fireEvent.click(screen.getByLabelText(/Está quitado/))
    fill('Tipo', 'Investment')
    expect(screen.queryByLabelText(/Está quitado/)).toBeNull()
    await act(async () => { fireEvent.click(panel.getByRole('button', { name: 'Cadastrar bem' })) })
    expect(writes()).toEqual([['POST', '/assets', { name: 'Fundo', type: 'Investment', isPaidOff: false, amount: '1500.50', referenceDate: '2026-10-01' }]])
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('nova avaliação mantém as anteriores à vista e o erro do servidor aparece sem perder o que foi digitado', async () => {
    await show()
    await click('Carro')
    fill('Quanto vale', '28000'); fill('Data da avaliação', '2026-10-10')
    writeStatus = 409
    await click('Salvar avaliação')
    expect(screen.getByRole('alert').textContent).toContain('Avaliação já salva por outra tela.')
    expect((screen.getByLabelText('Quanto vale') as HTMLInputElement).value).toBe('28000')
    writeStatus = 200
    await click('Salvar avaliação')
    expect(writes()[1]).toEqual(['POST', '/assets/a1/valuations', { amount: '28000', referenceDate: '2026-10-10' }])
    expect(screen.getByRole('dialog', { name: 'Carro' })).toBeTruthy()
    expect(document.querySelectorAll('.asset-valuations li')).toHaveLength(2)
    await click('Apagar avaliação de 01/01/2025')
    expect(writes()[2][1]).toBe('/assets/a1/valuations/v1')
  })

  it('remover pede confirmação e Esc fecha sem salvar', async () => {
    await show()
    await click('Carro')
    await click('Vendi ou não tenho mais este bem')
    expect(writes()).toEqual([])
    await click('Remover bem')
    expect(writes()).toEqual([['DELETE', '/assets/a1', undefined]])
    await click('Carro')
    fireEvent.keyDown(window, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes()).toHaveLength(1)
  })
})
