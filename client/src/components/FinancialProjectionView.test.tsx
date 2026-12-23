import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { FinancialCalendarMonthlyProjectionResponse } from '../api/financialCalendar'
import type { SixMonthPlan } from '../api/monthlyPlan'
import type { FinancialProjection, FoodProvision } from '../api/projection'
import { PlanningHub } from './PlanningHub'
import { sixMonths } from './monthlyPlanFixtures'
import { foodProvision, projection, projectionMonth } from './projectionFixtures'

beforeEach(() => { vi.setSystemTime(new Date('2026-11-30T15:00:00Z')) })
afterEach(() => { cleanup(); vi.useRealTimers(); vi.unstubAllGlobals() })

const json = (value: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } }))
const text = (element: Element | null) => (element?.textContent ?? '').replace(/[  ]/g, ' ')
const categories = [
  { id: 'cat-f', name: 'Alimentação', type: 'Expense', isActive: true, createdAt: '2026-01-01T00:00:00Z' },
  { id: 'cat-m', name: 'Mercado', type: 'Expense', isActive: true, createdAt: '2026-01-01T00:00:00Z' },
  { id: 'cat-r', name: 'Salário', type: 'Income', isActive: true, createdAt: '2026-01-01T00:00:00Z' },
]
const forecastSettings = { exists: false, isActive: false, accountId: null, accountName: null, hourlyRate: '0.00', hoursPerDay: '8', paymentDay: 5, paymentOffsetMonths: 1, taxReservePercent: '0.00', operationalReserve: '0.00', months: [], accounts: [] }

/** Avaliação da conta PF nos mesmos meses da projeção: risco médio em todos. */
const planOf = (url: URL): SixMonthPlan => {
  const months = projection(url.searchParams.get('from')!, Number(url.searchParams.get('months'))).scenarios[0].months
  return { ...sixMonths, scope: { ...sixMonths.scope, kind: 'primary', accountId: 'pf', accountName: 'Conta PF' }, summary: { ...sixMonths.summary, highestRiskMonths: [months[0].competence] },
    months: months.map(month => ({ ...sixMonths.months[1], competence: month.competence, closingBalance: '500.00', risk: 'Medium', riskReasons: ['UsesOverdraft'] })) }
}

const agendaMonth = { month: '2026-11', realizedIncome: '9999999999999.99', realizedExpense: '200.05', pendingIncome: '500.00', pendingExpense: '800.00', overdueIncome: '10.00', overdueExpense: '20.00', openingBalance: '1000.00', closingBalance: '-0.01',
  minimumProjectedBalance: '-500.25', firstNegativeProjectedDate: '2026-11-24', unavailableReason: null, cardPayments: '30.01', creditCardOutstanding: '40.02', budgetTarget: '100.00', budgetConsumption: '120.01', budgetStatus: 'Exceeded', creditCardProjectionComplete: false, periodKind: 'Current' as const }
const agendaMonths: FinancialCalendarMonthlyProjectionResponse = { from: '2026-11',
  months: [agendaMonth, { ...agendaMonth, month: '2026-12', firstNegativeProjectedDate: '2026-12-01', alreadyNegative: true, periodKind: 'Future' }],
  summary: { totalIncome: '123.45', totalExpense: '987.65', lowestClosingBalance: '-12.34', lowestBalanceMonth: '2026-12', monthsOverBudget: 1, monthsWithNegativeBalance: 2 } }

interface Stubs { agenda?: () => FinancialCalendarMonthlyProjectionResponse | Response; plan?: (url: URL) => SixMonthPlan; projection?: (url: URL) => FinancialProjection | Response; food?: FoodProvision; write?: (url: URL, init: RequestInit) => FoodProvision }
const stub = (stubs: Stubs = {}) => {
  let food = stubs.food ?? foodProvision
  const fetchMock = vi.fn((input: string, init: RequestInit = {}) => {
    const url = new URL(String(input), 'http://x')
    const method = init.method ?? 'GET'
    if (url.pathname === '/auth/csrf') return json({ token: 'csrf' })
    if (url.pathname.endsWith('/categories')) return json(categories)
    if (url.pathname.endsWith('/monthly-plan/projection')) {
      const value = stubs.projection ? stubs.projection(url) : projection(url.searchParams.get('from')!, Number(url.searchParams.get('months')))
      return value instanceof Response ? Promise.resolve(value) : json(value)
    }
    if (url.pathname.endsWith('/financial-calendar/monthly-projection') && stubs.agenda) { const value = stubs.agenda(); return value instanceof Response ? Promise.resolve(value) : json(value) }
    if (url.pathname.endsWith('/monthly-plan/six-months')) return json(stubs.plan?.(url) ?? planOf(url))
    if (url.pathname.endsWith('/monthly-plan/income-forecast')) return json(forecastSettings)
    if (url.pathname.includes('/monthly-plan/food-provision')) {
      if (method !== 'GET') food = stubs.write?.(url, init) ?? food
      return json(food)
    }
    return json({}, 404)
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}
const calls = (fetchMock: ReturnType<typeof stub>, method: string, part: string) =>
  fetchMock.mock.calls.filter(([input, init]) => (init?.method ?? 'GET') === method && new URL(String(input), 'http://x').pathname.includes(part))
const projectionQueries = (fetchMock: ReturnType<typeof stub>) => calls(fetchMock, 'GET', '/monthly-plan/projection').map(([input]) => new URL(String(input), 'http://x').searchParams)

const open = async (stubs: Stubs = {}) => {
  const fetchMock = stub(stubs)
  render(<PlanningHub workspaceId="w" initialTab="projection" />)
  await screen.findByRole('img', { name: /Saldo PF no fim de cada mês/ })
  return fetchMock
}
const show = (name: 'Já conhecido' | 'Até as metas') => fireEvent.click(screen.getByRole('radio', { name }))
const row = (month: string) => text(screen.getByRole('button', { name: month }).closest('tr'))
const detail = (month: string) => {
  const button = screen.getByRole('button', { name: month })
  if (button.getAttribute('aria-expanded') === 'false') fireEvent.click(button)
  return screen.getByRole('region', { name: `Detalhe de ${month}` })
}
/** Valor de uma linha do detalhe, pelo rótulo exato. */
const value = (region: HTMLElement, label: string) => text(within(region).getAllByText(label, { selector: 'dt' })[0].nextElementSibling)

describe('Projeção financeira no Planejamento', () => {
  it('abre na competência corrente, com 6 meses, um gráfico, uma tabela e um cenário por vez', async () => {
    const fetchMock = await open()
    const query = projectionQueries(fetchMock)[0]
    expect(query.get('from')).toBe('2026-11')
    expect(query.get('months')).toBe('6')
    expect((screen.getByLabelText('Horizonte') as HTMLSelectElement).value).toBe('6')
    expect((screen.getByRole('radio', { name: 'Já conhecido' }) as HTMLInputElement).checked).toBe(true)
    expect(screen.getAllByRole('img')).toHaveLength(1)
    expect(document.querySelectorAll('.proj-series')).toHaveLength(1)
    expect(screen.getAllByRole('button', { expanded: false }).filter(button => button.closest('.proj-months'))).toHaveLength(6)
  })

  it('Seis meses virou horizonte da Projeção; os cenários configuráveis continuam acessíveis', async () => {
    stub()
    render(<PlanningHub workspaceId="w" />)
    const tabs = screen.getAllByRole('tab').map(tab => tab.textContent)
    expect(tabs).toEqual(['Plano mensal', 'Projeção financeira', 'Dias úteis', 'Cenários configuráveis'])
  })

  it('no cenário já conhecido mostra risco, planejado e realizado; até as metas eles saem, porque não são desse cenário', async () => {
    await open()
    expect(text(screen.getByText('Meses de maior risco:').closest('p'))).toContain('Novembro de 2026')
    expect(row('Novembro de 2026')).toContain('Médio')
    const known = detail('Novembro de 2026')
    expect(text(known)).toContain('cabe no limite do cheque especial')
    expect(within(known).getByText('Planejado, projetado e realizado', { selector: 'summary' })).toBeTruthy()
    show('Até as metas')
    expect(row('Novembro de 2026')).not.toContain('Médio')
    expect(screen.queryByText('Meses de maior risco:')).toBeNull()
    expect(within(detail('Novembro de 2026')).queryByText('Planejado, projetado e realizado')).toBeNull()
  })

  it('outra conta mostra só o já conhecido, com o saldo e a variação dela, e não a projeção da conta PF', async () => {
    const fetchMock = await open({ plan: url => url.searchParams.get('accountId') !== 'b' ? planOf(url)
      : { ...planOf(url), scope: { ...planOf(url).scope, kind: 'account', accountId: 'b', accountName: 'Conta B' }, months: planOf(url).months.map(month => ({ ...month, closingBalance: '77.00', balanceChange: '-3.00', overdraftUsed: '0.00' })) } })
    show('Até as metas')
    const select = screen.getByLabelText('Conta do planejamento') as HTMLSelectElement
    select.append(new Option('Conta B', 'account:b')); fireEvent.change(select, { target: { value: 'account:b' } })
    expect(await screen.findByRole('img', { name: /^Saldo no fim de cada mês, Já conhecido/ })).toBeTruthy()
    expect(row('Novembro de 2026')).toMatch(/-R\$ 3,00\s*R\$ 77,00\s*R\$ 0,00\s*Médio/)
    expect(screen.queryByRole('radiogroup', { name: 'Cenário' })).toBeNull()
    expect(screen.getByText(/O cenário até as metas existe na conta pessoal/)).toBeTruthy()
    fireEvent.change(select, { target: { value: 'all' } })
    await waitFor(() => expect(calls(fetchMock, 'GET', '/six-months')).toHaveLength(3))
    expect(projectionQueries(fetchMock)).toHaveLength(2) // com todas as contas somadas os cenários da conta PF não se aplicam
  })

  it('"Ver recuperação" destaca a saída do cheque especial e recebe o foco', async () => {
    stub()
    render(<PlanningHub workspaceId="w" initialTab="projection" recoveryScope={{ kind: 'account', accountId: 'pf' }} />)
    const title = await screen.findByRole('heading', { name: /Recuperação do cheque especial · Conta PF/ })
    expect(document.activeElement).toBe(title)
    expect(text(title.parentElement)).toContain('a conta não usa o cheque especial até')
    expect((screen.getByLabelText('Horizonte') as HTMLSelectElement).value).toBe('13')
  })

  // Mesma regra da Visão Geral: vale o menor saldo do mês, não o do fim, e uma volta ao negativo adia a saída.
  it.each<[string, (string | null)[], boolean, string]>([
    ['saída com dado parcial', ['-10.00', '-0.01', '5.00', '9.00'], false, 'a conta sai do cheque especial em Janeiro de 2027. Parte dos dados desse período está incompleta'],
    ['volta ao negativo', ['-10.00', '5.00', '-1.00', '9.00'], true, 'a conta sai do cheque especial em Fevereiro de 2027.'],
    ['sem saída', ['-10.00', '-5.00', '-1.00', '-9.00'], true, 'ainda usa o cheque especial em Fevereiro de 2027, o último mês do período.'],
    ['saldo desconhecido', ['-10.00', null, '1.00', '9.00'], true, 'Falta saldo projetado em parte do período'],
  ])('recuperação: %s', async (_, minimums, complete, expected) => {
    stub({ plan: url => { const plan = planOf(url); return { ...plan, months: plan.months.slice(0, 4).map((month, index) => ({ ...month, minimumProjectedBalance: minimums[index], coverage: { ...month.coverage, dataComplete: complete } })) } } })
    render(<PlanningHub workspaceId="w" initialTab="projection" recoveryScope={{ kind: 'account', accountId: 'pf' }} />)
    const title = await screen.findByRole('heading', { name: /Recuperação do cheque especial/ })
    expect(text(title.parentElement)).toContain(expected)
    if (complete) expect(text(title.parentElement)).not.toContain('incompleta')
  })

  it('entradas e saídas: uma consulta só, ao abrir, com os meses e a conta da projeção', async () => {
    const fetchMock = await open({ agenda: () => agendaMonths })
    const month = detail('Novembro de 2026')
    const agendaCalls = () => calls(fetchMock, 'GET', '/financial-calendar/monthly-projection')
    expect(agendaCalls()).toHaveLength(0)
    fireEvent.click(within(month).getByText('Entradas e saídas da conta'))
    await waitFor(() => expect(value(month, 'Despesas pendentes')).toBe('R$ 800,00'))
    expect(Object.fromEntries(new URL(String(agendaCalls()[0][0]), 'http://x').searchParams)).toEqual({ from: '2026-11', months: '6', accountId: 'pf' })
    expect(value(month, 'Entrou na conta em receitas')).toBe('R$ 9.999.999.999.999,99')
    expect(value(month, 'Faturas ainda devidas (já nas pendentes)')).toBe('R$ 40,02')
    expect(value(month, 'Situação da meta')).toBe('Meta ultrapassada')
    expect(text(month)).toContain('Primeiro saldo negativo em 24/11/2026.')
    expect(text(month)).toContain('Pendências vencidas: receitas R$ 10,00 · despesas R$ 20,00')
    expect(within(month).getByText('Dado parcial.')).toBeTruthy()
    // O mês que já começa negativo não ganha um "primeiro dia negativo".
    const december = detail('Dezembro de 2026')
    fireEvent.click(within(december).getByText('Entradas e saídas da conta'))
    await waitFor(() => expect(text(december)).toContain('O mês já começa com saldo negativo.'))
    fireEvent.click(screen.getByText('Entradas e saídas do período'))
    await waitFor(() => expect(value(document.body, 'Receitas no período')).toBe('R$ 123,45'))
    expect(value(document.body, 'Menor saldo no fim de um mês')).toBe('-R$ 12,34 em Dezembro de 2026')
    expect(agendaCalls()).toHaveLength(1)
  })

  it('entradas e saídas: só no já conhecido; falha não inventa valores e permite tentar de novo', async () => {
    let fail = true
    await open({ agenda: () => fail ? new Response(null, { status: 503 }) : agendaMonths })
    const month = detail('Novembro de 2026')
    fireEvent.click(within(month).getByText('Entradas e saídas da conta'))
    const alert = await within(month).findByRole('alert')
    expect(within(month).queryByText('Despesas pendentes')).toBeNull()
    fail = false
    fireEvent.click(within(alert.parentElement!).getByRole('button', { name: /Tentar/ }))
    await waitFor(() => expect(value(month, 'Despesas pendentes')).toBe('R$ 800,00'))
    show('Até as metas')
    expect(within(detail('Novembro de 2026')).queryByText('Entradas e saídas da conta')).toBeNull()
    expect(screen.queryByText('Entradas e saídas do período')).toBeNull()
  })

  it('abre a Agenda do mês na conta mostrada', async () => {
    stub(); const agenda = vi.fn()
    render(<PlanningHub workspaceId="w" initialTab="projection" onNavigateToAgenda={agenda} />)
    await screen.findByRole('img', { name: /Saldo PF no fim de cada mês/ })
    fireEvent.click(within(detail('Dezembro de 2026')).getByRole('button', { name: 'Abrir a Agenda deste mês' }))
    expect(agenda).toHaveBeenCalledWith('2026-12', 'pf')
  })

  it.each([13, 24, 36])('troca o horizonte para %i meses e refaz a consulta', async months => {
    const fetchMock = await open()
    fireEvent.change(screen.getByLabelText('Horizonte'), { target: { value: String(months) } })
    await waitFor(() => expect(projectionQueries(fetchMock).at(-1)?.get('months')).toBe(String(months)))
    await waitFor(() => expect(document.querySelectorAll('.proj-months__row')).toHaveLength(months))
  })

  it('altera a competência inicial e consulta de novo a partir dela', async () => {
    const fetchMock = await open()
    fireEvent.change(screen.getByLabelText('Competência inicial'), { target: { value: '2027-02' } })
    await waitFor(() => expect(projectionQueries(fetchMock).at(-1)?.get('from')).toBe('2027-02'))
    expect(await screen.findByRole('button', { name: 'Fevereiro de 2027' })).toBeTruthy()
  })

  it('troca de cenário mudando os valores do mês, sem nova consulta nem recálculo', async () => {
    const fetchMock = await open()
    expect(row('Novembro de 2026')).toMatch(/R\$ 1\.500,00\s*R\$ 500,00\s*R\$ 0,00/)
    show('Até as metas')
    expect(row('Novembro de 2026')).toMatch(/-R\$ 500,00\s*-R\$ 1\.500,00\s*R\$ 1\.500,00/)
    expect(screen.getByRole('img', { name: /Até as metas/ })).toBeTruthy()
    expect(screen.getByText(/inclui os juros do uso a mais do limite/)).toBeTruthy()
    expect(projectionQueries(fetchMock)).toHaveLength(1)
  })

  it('mostra recuperação negativa como piora, com valor negativo e aviso', async () => {
    await open()
    expect(text(detail('Novembro de 2026'))).not.toContain('aumentou')
    show('Até as metas')
    const month = detail('Novembro de 2026') // o mês aberto continua aberto ao trocar de cenário
    expect(value(month, 'Recuperação mensal do limite')).toBe('-R$ 500,00')
    expect(value(month, 'Recuperação acumulada')).toBe('-R$ 500,00')
    expect(text(month)).toContain('A utilização do limite aumentou neste mês.')
  })

  it('mostra saldo positivo e ausência de utilização do limite', async () => {
    await open({ projection: url => projection(url.searchParams.get('from')!, 6, () => ({
      overdraft: { limit: '3000.00', usedStart: '0.00', usedEnd: '0.00', available: '3000.00', monthlyRecovery: '0.00', cumulativeRecovery: '0.00', positiveBalance: '1500.00' },
    })) })
    const month = detail('Novembro de 2026')
    expect(value(month, 'Saldo positivo')).toBe('R$ 1.500,00')
    expect(value(month, 'Limite do cheque especial utilizado')).toBe('R$ 0,00')
    expect(text(month)).not.toContain('aumentou')
  })

  it('apresenta valores nulos como indisponíveis, nunca como R$ 0,00, e sem ponto no gráfico', async () => {
    await open({ projection: url => projection(url.searchParams.get('from')!, 6, (competence, scenario, index) => index === 0
      ? { overdraft: null, complete: false, quality: ['OverdraftChargesNotEstimated'], pf: { ...projectionMonth(competence, scenario).pf, result: null, closing: null } }
      : {}) })
    expect(row('Novembro de 2026').match(/Indisponível/g)).toHaveLength(3)
    const month = detail('Novembro de 2026')
    expect(value(month, 'Saldo final PF do mês')).toBe('Indisponível')
    expect(value(month, 'Limite do cheque especial utilizado')).toBe('Indisponível')
    expect(text(month)).toContain('Projeção parcial')
    expect(document.querySelectorAll('.proj-series circle')).toHaveLength(5)
  })

  it('agrupa avisos repetidos por código e permite consultar as competências em que ocorrem', async () => {
    await open({ projection: url => ({ ...projection(url.searchParams.get('from')!, 6, (_c, scenario, index) => index >= 3 && scenario === 'Ceilings'
      ? { complete: false, quality: ['CardsCeilingExceeded', 'IncomeReceiptAmbiguous'] } : {}), notes: ['FoodKnownFromCategorizedPurchasesOnly', 'FoodCategoriesInferred', 'OverdraftChargesNotEstimated'] }) })
    show('Até as metas')
    const section = screen.getByText('Avisos sobre os dados (5)').closest('details')!
    expect(text(section).match(/O consumo de cartões já excede a meta/g)).toHaveLength(1)
    expect(text(section)).toContain('Mais de uma competência disputa o mesmo recebimento')
    expect(text(section)).toContain('Projeção parcial · A alimentação já reconhecida considera só compras de cartão com categoria alimentar')
    expect(text(section)).toContain('Informação · As categorias de alimentação foram inferidas pelo nome')
    expect(text(section)).toContain('juros e IOF futuros não são estimados')
    const ceiling = within(section).getAllByText(/Competências \(3\)/)[0]
    expect(text(ceiling.closest('details'))).toMatch(/Fevereiro de 2027, Março de 2027, Abril de 2027/)
    show('Já conhecido') // os avisos são os do cenário na tela
    expect(text(document.querySelector('.proj-quality'))).not.toContain('excede a meta')
  })

  it('mostra o detalhe na linha do mês, diferenciando consumo de cartão de desembolso bancário', async () => {
    await open()
    const month = detail('Dezembro de 2026')
    expect(month.closest('tr')!.previousElementSibling!.textContent).toContain('dez/26')
    for (const title of ['Receita PJ', 'Orçamento PF', 'Fluxo de caixa PF', 'Cheque especial']) expect(within(month).getByText(title, { selector: 'summary' })).toBeTruthy()
    expect(value(month, 'Repasse PJ → PF projetado')).toContain('R$ 6.000,00')
    expect(value(month, 'Pagamentos de faturas')).toBe('R$ 2.500,00')
    expect(value(month, 'Consumo dos cartões')).toBe('R$ 3.000,00')
    expect(value(month, 'Margem dos cartões')).toBe('R$ 1.500,00')
    expect(text(month)).toContain('o consumo do cartão não é desembolso bancário')
    fireEvent.click(screen.getByRole('button', { name: 'Dezembro de 2026' }))
    expect(screen.queryByRole('region', { name: /Detalhe de/ })).toBeNull()
  })

  it('tocar no gráfico abre o mês na tabela; o teclado usa só a tabela', async () => {
    await open()
    const areas = document.querySelectorAll('.proj-chart__hit')
    expect([...areas].every(area => !area.hasAttribute('tabindex'))).toBe(true)
    fireEvent.click(areas[1])
    expect(screen.getByRole('region', { name: 'Detalhe de Dezembro de 2026' })).toBeTruthy()
  })

  it('avisa quando o período pedido passa do alcance da projeção', async () => {
    await open({ projection: url => projection(url.searchParams.get('from')!, 4) })
    expect(screen.getByText(/alcança 36 meses a partir do mês corrente: aqui são 4/)).toBeTruthy()
  })

  it('tem gráfico escalável, sem largura fixa que force rolagem da página', async () => {
    await open()
    for (const svg of document.querySelectorAll('.proj-chart svg')) { expect(svg.getAttribute('viewBox')).toBeTruthy(); expect(svg.getAttribute('width')).toBeNull() }
  })

  it('só faz leituras ao abrir e ao mudar filtros: nenhuma alteração financeira', async () => {
    const fetchMock = await open()
    fireEvent.change(screen.getByLabelText('Horizonte'), { target: { value: '13' } })
    await waitFor(() => expect(projectionQueries(fetchMock)).toHaveLength(2))
    expect(fetchMock.mock.calls.filter(([, init]) => (init?.method ?? 'GET') !== 'GET')).toEqual([])
  })

  it('mostra erro e permite tentar novamente', async () => {
    let attempt = 0
    await Promise.resolve(stub({ projection: url => (attempt++ === 0 ? new Response('{}', { status: 500 }) : projection(url.searchParams.get('from')!, 6)) }))
    render(<PlanningHub workspaceId="w" initialTab="projection" />)
    fireEvent.click(await screen.findByRole('button', { name: 'Tentar novamente' }))
    expect(await screen.findByRole('button', { name: 'Novembro de 2026' })).toBeTruthy()
  })
})

describe('Provisão de alimentação', () => {
  it('carrega o valor de referência sem gravar nada e sinaliza que ainda não foi configurado', async () => {
    const fetchMock = await open()
    await screen.findByLabelText('Valor mensal padrão da provisão')
    expect((screen.getByLabelText('Valor mensal padrão da provisão') as HTMLInputElement).value).toBe('2000,00')
    expect(screen.getByText(/ainda não gravado/)).toBeTruthy()
    expect((screen.getByRole('checkbox', { name: 'Alimentação' }) as HTMLInputElement).checked).toBe(true)
    expect(screen.queryByRole('checkbox', { name: 'Salário' })).toBeNull()
    expect(fetchMock.mock.calls.filter(([, init]) => (init?.method ?? 'GET') !== 'GET')).toEqual([])
  })

  it('salva valor e categorias por identificador e atualiza a projeção', async () => {
    const fetchMock = await open({ write: () => ({ monthlyAmount: '2500.00', amountConfigured: true, categoryIds: ['cat-f', 'cat-m'], categoriesInferred: false, monthAmounts: {} }) })
    await screen.findByLabelText('Valor mensal padrão da provisão')
    fireEvent.change(screen.getByLabelText('Valor mensal padrão da provisão'), { target: { value: '2.500,00' } })
    fireEvent.click(screen.getByRole('checkbox', { name: 'Mercado' }))
    const before = projectionQueries(fetchMock).length
    fireEvent.click(screen.getByRole('button', { name: 'Salvar provisão' }))
    await waitFor(() => expect(calls(fetchMock, 'PUT', '/food-provision')).toHaveLength(1))
    expect(JSON.parse(String(calls(fetchMock, 'PUT', '/food-provision')[0][1]!.body))).toEqual({ monthlyAmount: '2500.00', categoryIds: ['cat-f', 'cat-m'] })
    await waitFor(() => expect(projectionQueries(fetchMock).length).toBeGreaterThan(before))
  })

  it('ajusta uma competência e restaura o padrão', async () => {
    const fetchMock = await open({ write: (url, init) => init.method === 'DELETE'
      ? { ...foodProvision, amountConfigured: true, monthAmounts: {} }
      : { ...foodProvision, amountConfigured: true, monthAmounts: { [decodeURIComponent(url.pathname.split('/').pop()!)]: '3000.00' } } })
    await screen.findByLabelText('Valor mensal padrão da provisão')
    detail('Dezembro de 2026') // o ajuste vale para o mês aberto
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
    const fetchMock = await open()
    await screen.findByLabelText('Valor mensal padrão da provisão')
    fireEvent.change(screen.getByLabelText('Valor mensal padrão da provisão'), { target: { value: 'abc' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar provisão' }))
    expect((await screen.findByRole('alert')).textContent).toContain('Valor inválido')
    expect(calls(fetchMock, 'PUT', '/food-provision')).toHaveLength(0)
    fireEvent.click(screen.getByRole('checkbox', { name: 'Alimentação' }))
    expect((screen.getByRole('button', { name: 'Salvar provisão' }) as HTMLButtonElement).disabled).toBe(true)
  })
})
