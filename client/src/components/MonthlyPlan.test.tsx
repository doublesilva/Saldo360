import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { MonthlyPlan, PlanHistoryEntry, SixMonthPlan, WorkingDays } from '../api/monthlyPlan'
import { PlanningHub } from './PlanningHub'
import { WorkingCalendarView } from './WorkingCalendarView'
import { FinancialSimulator } from './FinancialSimulator'
import { emptyMonthlyPlan, monthlyPlan, sixMonths, workingDays } from './monthlyPlanFixtures'

afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.useRealTimers() })

const json = (value: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } }))
const text = (element: Element | null) => (element?.textContent ?? '').replace(/[  ]/g, ' ')
const categories = [
  { id: 'cat-f', name: 'Alimentação', type: 'Expense', isActive: true, createdAt: '2026-01-01T00:00:00Z' },
  { id: 'cat-h', name: 'Moradia', type: 'Expense', isActive: true, createdAt: '2026-01-01T00:00:00Z' },
  { id: 'cat-r', name: 'Receitas', type: 'Income', isActive: true, createdAt: '2026-01-01T00:00:00Z' },
]

const budgetSummary = (competence: string) => ({
  state: 'Complete', competence, scopeKind: 'pf', notes: [], reasons: [], totalTargetOrigin: 'Inherited', totalTargetFrom: '2026-01',
  total: { target: '9000.00', targetDefined: true, realized: '4900.00', committed: '900.00', estimated: '0.00', projected: '5800.00', margin: '3200.00', excess: null, excessRealized: null, realizedPercent: '54.4', projectedPercent: '64.4', status: 'WithinTarget' },
})

interface Stubs { plan?: MonthlyPlan | ((url: URL) => MonthlyPlan); six?: SixMonthPlan; days?: WorkingDays; history?: PlanHistoryEntry[]; write?: (url: URL, init: RequestInit) => Promise<Response> | undefined }
const stub = (stubs: Stubs = {}) => {
  const fetchMock = vi.fn((input: string, init: RequestInit = {}) => {
    const url = new URL(String(input), 'http://x')
    const method = init.method ?? 'GET'
    if (url.pathname === '/auth/csrf') return json({ token: 'csrf' })
    if (url.pathname.endsWith('/categories')) return json(categories)
    if (method !== 'GET') return stubs.write?.(url, init) ?? json({ id: 'new', competence: '2026-10', linesCopied: 0 }, method === 'POST' ? 201 : 200)
    if (url.pathname.endsWith('/monthly-plan/six-months')) return json(stubs.six ?? sixMonths)
    if (url.pathname.endsWith('/monthly-plan/working-days')) return json(stubs.days ?? workingDays)
    if (url.pathname.endsWith('/monthly-plan/history')) return json(stubs.history ?? [])
    if (url.pathname.endsWith('/monthly-plan/hourly-income')) return json({ competence: '2026-10', hourlyRate: url.searchParams.get('hourlyRate'), hoursPerDay: url.searchParams.get('hoursPerDay'), billableDays: Number(url.searchParams.get('billableDays')), businessDays: 22, amount: '24000.00' })
    if (url.pathname.endsWith('/financial-dashboard/budget-summary')) return json(budgetSummary(url.searchParams.get('competence') ?? '2026-10'))
    if (url.pathname.endsWith('/monthly-plan')) return json(typeof stubs.plan === 'function' ? stubs.plan(url) : stubs.plan ?? monthlyPlan)
    return json({}, 404)
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}
const calls = (fetchMock: ReturnType<typeof stub>, method: string, suffix: string) =>
  fetchMock.mock.calls.filter(([input, init]) => (init?.method ?? 'GET') === method && new URL(String(input), 'http://x').pathname.endsWith(suffix))
const bodyOf = (call: unknown[]) => JSON.parse(String((call[1] as RequestInit).body))
const planQueries = (fetchMock: ReturnType<typeof stub>) => calls(fetchMock, 'GET', '/monthly-plan').map(([input]) => new URL(String(input), 'http://x').searchParams)

const open = async (stubs: Stubs = {}) => {
  const fetchMock = stub(stubs)
  render(<PlanningHub workspaceId="w" />)
  await screen.findByRole('article', { name: 'Receitas: planejado, projetado e realizado' })
  return fetchMock
}

describe('PlanningHub — plano mensal', () => {
  it('abre no plano mensal da conta principal com planejado, projetado, realizado e desvios vindos do backend', async () => {
    const fetchMock = await open()

    const income = screen.getByRole('article', { name: 'Receitas: planejado, projetado e realizado' })
    expect(text(income)).toContain('R$ 7.500,50')
    expect(text(income)).toContain('Desvio do realizado')
    expect(text(income)).toContain('Planejamento mensal')
    const consumption = screen.getByRole('article', { name: 'Despesas: planejado, projetado e realizado' })
    expect(text(consumption)).toMatch(/Planejado\s*R\$ 4\.500,00/)
    expect(text(consumption)).toMatch(/Efetivo\s*R\$ 1\.200,00/)
    const query = planQueries(fetchMock)[0]
    expect(query.get('scope')).toBe('primary')
    expect(query.get('competence')).toMatch(/^\d{4}-\d{2}$/)
    expect(screen.getByRole('tab', { name: 'Plano mensal' }).getAttribute('aria-selected')).toBe('true')
  })

  it('mostra “Não definido” e a pendência quando o mês não tem planejamento, sem zero fictício', async () => {
    await open({ plan: emptyMonthlyPlan })

    expect(text(screen.getByRole('article', { name: 'Receitas: planejado, projetado e realizado' }))).toMatch(/Planejado\s*Não definido/)
    expect(text(screen.getByRole('article', { name: 'Despesas: planejado, projetado e realizado' }))).toMatch(/Planejado\s*Sem plano só desta conta/)
    expect(text(screen.getByRole('article', { name: 'Resultado e reservas planejados' }))).toContain('Não definido')
    expect(text(screen.getByRole('region', { name: 'Pendências do planejamento' }))).toContain('Este mês ainda não tem planejamento')
    expect(screen.getByText('Nenhuma linha neste mês para a conta selecionada.')).toBeTruthy()
    expect(screen.getByText('Nenhuma meta por grupo ou categoria neste mês.')).toBeTruthy()
  })

  it('numa conta só, explica que a meta é do mês inteiro em vez de dizer “Não definido”; com todas as contas, “Não definido” continua valendo', async () => {
    await open({ plan: emptyMonthlyPlan })
    const expenses = text(screen.getByRole('article', { name: 'Despesas: planejado, projetado e realizado' }))
    expect(expenses).not.toContain('Não definido')
    expect(expenses).toContain('A meta de gasto vale para o mês inteiro')
    expect(text(screen.getByRole('article', { name: 'Resultado e reservas planejados' }))).toContain('a meta de gasto não é dividida entre as contas')
    cleanup()

    await open({ plan: { ...emptyMonthlyPlan, scope: { ...emptyMonthlyPlan.scope, kind: 'all' } } })
    expect(text(screen.getByRole('article', { name: 'Despesas: planejado, projetado e realizado' }))).toMatch(/Planejado\s*Não definido/)
  })

  it('lista linhas com valor original e vigente, conta PF/PJ e categoria', async () => {
    await open()

    const lines = within(screen.getByRole('region', { name: 'Receitas, despesas e transferências planejadas' }))
    const rent = lines.getByRole('row', { name: /Aluguel/ })
    expect(text(rent)).toContain('Despesa · Fixa')
    expect(text(rent)).toContain('Conta A · PF')
    expect(text(rent)).toContain('Moradia')
    expect(text(rent)).toContain('R$ 1.800,00')
    expect(text(rent)).toContain('R$ 2.000,00')
    expect(text(rent)).toContain('+R$ 200,00')
    expect(text(lines.getByRole('row', { name: /Salário/ }))).toContain('05/10/2026')
  })

  it('mostra as metas do Orçamento só para consulta, com colunas que somam o projetado, e leva ao Orçamento para editar', async () => {
    stub()
    const toBudgets = vi.fn()
    render(<PlanningHub workspaceId="w" initialCompetence="2026-10" onNavigateToBudgets={toBudgets} />)
    const goals = within(await screen.findByRole('region', { name: 'Metas do Orçamento' }))

    const food = goals.getByRole('row', { name: /Alimentação/ })
    expect(text(food)).toContain('R$ 2.500,00')
    expect(text(food)).toContain('R$ 600,00')
    expect(text(food)).toContain('conta R$ 400,00 + cartão R$ 200,00')
    expect(text(food)).toContain('R$ 700,00')
    expect(text(food)).toContain('R$ 1.800,00')
    expect(text(food)).toContain('Dentro da meta')
    const cards = goals.getByRole('row', { name: /Todos os cartões/ })
    expect(text(cards)).toContain('Perto da meta')
    expect(text(cards)).toContain('excederia em R$ 100,00 com o previsto')
    // A meta total vem do mesmo resumo da página Orçamento.
    expect(await goals.findByText('R$ 9.000,00', { normalizer: value => value.replace(/\s/g, ' ') })).toBeTruthy()

    expect(goals.queryByRole('button', { name: /Revisar|Remover|Histórico/ })).toBeNull()
    expect(screen.queryByRole('button', { name: /Definir limite/ })).toBeNull()
    fireEvent.click(goals.getByRole('button', { name: 'Editar no Orçamento' }))
    expect(toBudgets).toHaveBeenCalledWith('2026-10')
  })

  it('troca a conta sem recarregar a página e consulta a conta escolhida e o consolidado', async () => {
    const fetchMock = await open()

    fireEvent.change(screen.getByLabelText('Conta do planejamento'), { target: { value: 'account:pj' } })
    await waitFor(() => expect(planQueries(fetchMock).some(query => query.get('scope') === 'account' && query.get('accountId') === 'pj')).toBe(true))
    fireEvent.change(screen.getByLabelText('Conta do planejamento'), { target: { value: 'all' } })
    await waitFor(() => expect(planQueries(fetchMock).some(query => query.get('scope') === 'all')).toBe(true))
    const options = within(screen.getByLabelText('Conta do planejamento')).getAllByRole('option').map(option => text(option))
    expect(options).toContain('Conta B · PJ')
  })

  it('muda a competência e consulta o mês escolhido', async () => {
    const fetchMock = await open()

    fireEvent.change(screen.getByLabelText('Competência'), { target: { value: '2026-12' } })

    await waitFor(() => expect(planQueries(fetchMock).some(query => query.get('competence') === '2026-12')).toBe(true))
  })

  it('não mostra percentual quando o planejado cobre só parte, diz o motivo e repete o mesmo valor no resultado', async () => {
    const consumption = { ...monthlyPlan.execution.consumption, planned: '1000.00', plannedSource: 'Budget', realizedDifference: null, projectedDifference: null, executionPercent: null, projectedPercent: null, reasons: ['PlannedBaseIncomplete'] }
    await open({ plan: { ...monthlyPlan, planned: { ...monthlyPlan.planned, expense: '1000.00', expenseSource: 'Budget', result: null }, execution: { ...monthlyPlan.execution, consumption } } })

    const card = screen.getByRole('article', { name: 'Despesas: planejado, projetado e realizado' })
    expect(text(card)).toMatch(/Planejado\s*R\$ 1\.000,00/)
    expect(text(card)).toContain('cobre só parte')
    expect(text(card)).not.toContain('%')
    expect(text(screen.getByRole('article', { name: 'Resultado e reservas planejados' }))).toMatch(/Despesas planejadas\s*R\$ 1\.000,00 · Soma das metas por categoria/)
  })

  it('mostra as pendências do backend', async () => {
    await open({ plan: { ...monthlyPlan, pendencies: [{ code: 'MovementsInReview', count: 3 }] } })

    expect(text(screen.getByRole('region', { name: 'Pendências do planejamento' }))).toContain('movimentações aguardando sua decisão')
  })

  it('exibe uma falha de carregamento com nova tentativa', async () => {
    let attempts = 0
    stub({ plan: () => { attempts += 1; throw new Error('nunca chega') } })
    vi.stubGlobal('fetch', vi.fn((input: string) => {
      const url = new URL(String(input), 'http://x')
      if (url.pathname.endsWith('/categories')) return json(categories)
      attempts += 1
      return attempts === 1 ? json({ title: 'Falha temporária.' }, 500) : json(monthlyPlan)
    }))
    render(<PlanningHub workspaceId="w" />)

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('Falha temporária')
    fireEvent.click(screen.getByRole('button', { name: 'Tentar novamente' }))
    await screen.findByRole('article', { name: 'Receitas: planejado, projetado e realizado' })
  })
})

describe('PlanningHub — edição do orçamento', () => {
  it('adiciona uma receita planejada com o valor exato em texto e atualiza a visão', async () => {
    const fetchMock = await open()
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar receita' }))
    const form = screen.getByRole('dialog', { name: /Adicionar receita planejada/ })

    fireEvent.change(within(form).getByLabelText('Descrição'), { target: { value: 'Consultoria' } })
    fireEvent.change(within(form).getByLabelText('Conta'), { target: { value: 'pj' } })
    fireEvent.change(within(form).getByLabelText('Valor planejado'), { target: { value: '9.999,05' } })
    fireEvent.change(within(form).getByLabelText('Data esperada (opcional)'), { target: { value: '2026-10-10' } })
    const before = planQueries(fetchMock).length
    fireEvent.click(within(form).getByRole('button', { name: 'Salvar' }))

    await waitFor(() => expect(calls(fetchMock, 'POST', '/monthly-plan/lines')).toHaveLength(1))
    const sent = bodyOf(calls(fetchMock, 'POST', '/monthly-plan/lines')[0])
    expect(sent).toMatchObject({ kind: 'Income', nature: 'Recurring', description: 'Consultoria', accountId: 'pj', amount: '9999.05', expectedDate: '2026-10-10', categoryId: null })
    expect((calls(fetchMock, 'POST', '/monthly-plan/lines')[0][1] as RequestInit).headers).toMatchObject({ 'X-CSRF-TOKEN': 'csrf' })
    await waitFor(() => expect(planQueries(fetchMock).length).toBeGreaterThan(before))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(await screen.findByText('Linha adicionada ao planejamento.')).toBeTruthy()
  })

  it('não envia valor inválido, zero a mais ou descrição vazia', async () => {
    const fetchMock = await open()
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar despesa' }))
    const form = screen.getByRole('dialog', { name: /Adicionar despesa planejada/ })

    fireEvent.change(within(form).getByLabelText('Descrição'), { target: { value: 'Mercado' } })
    fireEvent.change(within(form).getByLabelText('Valor planejado'), { target: { value: '10,005' } })
    fireEvent.click(within(form).getByRole('button', { name: 'Salvar' }))
    expect((await within(form).findByRole('alert')).textContent).toContain('duas casas decimais')
    fireEvent.change(within(form).getByLabelText('Valor planejado'), { target: { value: '' } })
    fireEvent.click(within(form).getByRole('button', { name: 'Salvar' }))
    await waitFor(() => expect(within(form).getByRole('alert').textContent).toContain('Informe o valor'))
    expect(calls(fetchMock, 'POST', '/monthly-plan/lines')).toHaveLength(0)
  })

  it('reserva só existe para despesa e avisa que não é saída bancária', async () => {
    await open()
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar despesa' }))
    const expense = screen.getByRole('dialog', { name: /Adicionar despesa planejada/ })
    expect(within(within(expense).getByLabelText('Natureza')).getAllByRole('option').map(option => text(option))).toContain('Reserva / provisão')
    fireEvent.change(within(expense).getByLabelText('Natureza'), { target: { value: 'Reserve' } })
    expect(text(expense)).toContain('não são saída bancária')
    fireEvent.click(within(expense).getByRole('button', { name: 'Cancelar' }))

    fireEvent.click(screen.getByRole('button', { name: 'Adicionar receita' }))
    const income = screen.getByRole('dialog', { name: /Adicionar receita planejada/ })
    expect(within(within(income).getByLabelText('Natureza')).getAllByRole('option').map(option => text(option))).not.toContain('Reserva / provisão')
  })

  it('calcula a receita por hora no backend: pré-visualiza o valor e envia os parâmetros sem valor próprio', async () => {
    const fetchMock = await open()
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar receita' }))
    const form = screen.getByRole('dialog', { name: /Adicionar receita planejada/ })

    fireEvent.change(within(form).getByLabelText('Descrição'), { target: { value: 'Serviços PJ' } })
    fireEvent.click(within(form).getByLabelText('Por hora trabalhada'))
    fireEvent.change(within(form).getByLabelText('Valor por hora'), { target: { value: '150' } })
    fireEvent.change(within(form).getByLabelText('Horas por dia'), { target: { value: '8' } })
    fireEvent.change(within(form).getByLabelText('Dias faturáveis'), { target: { value: '20' } })

    await waitFor(() => expect(text(form)).toContain('Valor esperado do mês: R$ 24.000,00'))
    expect(text(form)).toContain('22 dia(s) útil(eis)')
    const preview = calls(fetchMock, 'GET', '/monthly-plan/hourly-income').at(-1)!
    const query = new URL(String(preview[0]), 'http://x').searchParams
    expect([query.get('hourlyRate'), query.get('hoursPerDay'), query.get('billableDays')]).toEqual(['150.00'.replace('.00', ''), '8', '20'])
    fireEvent.click(within(form).getByRole('button', { name: 'Salvar' }))

    await waitFor(() => expect(calls(fetchMock, 'POST', '/monthly-plan/lines')).toHaveLength(1))
    const sent = bodyOf(calls(fetchMock, 'POST', '/monthly-plan/lines')[0])
    expect(sent).toMatchObject({ kind: 'Income', hourlyRate: '150', hoursPerDay: '8', billableDays: 20 })
    expect(sent.amount).toBeUndefined()
  })

  it('revisa uma linha preservando o histórico com o motivo informado', async () => {
    const fetchMock = await open()
    const row = screen.getByRole('row', { name: /Aluguel/ })

    fireEvent.click(within(row).getByRole('button', { name: 'Revisar' }))
    const form = screen.getByRole('dialog', { name: /Revisar despesa planejada/ })
    expect((within(form).getByLabelText('Valor planejado') as HTMLInputElement).value).toBe('2000,00')
    fireEvent.change(within(form).getByLabelText('Valor planejado'), { target: { value: '2.150,00' } })
    fireEvent.change(within(form).getByLabelText('Motivo da revisão (opcional)'), { target: { value: 'Reajuste anual' } })
    fireEvent.click(within(form).getByRole('button', { name: 'Salvar' }))

    await waitFor(() => expect(calls(fetchMock, 'PUT', '/monthly-plan/lines/l2')).toHaveLength(1))
    expect(bodyOf(calls(fetchMock, 'PUT', '/monthly-plan/lines/l2')[0])).toMatchObject({ kind: 'Expense', amount: '2150.00', note: 'Reajuste anual', categoryId: 'cat-h' })
  })

  it('remove uma linha só depois da confirmação', async () => {
    const fetchMock = await open()
    const confirm = vi.fn((_message?: string) => false)
    vi.stubGlobal('confirm', confirm)
    const row = () => screen.getByRole('row', { name: /Aluguel/ })

    fireEvent.click(within(row()).getByRole('button', { name: 'Remover' }))
    expect(calls(fetchMock, 'DELETE', '/monthly-plan/lines/l2')).toHaveLength(0)
    confirm.mockReturnValue(true)
    fireEvent.click(within(row()).getByRole('button', { name: 'Remover' }))

    await waitFor(() => expect(calls(fetchMock, 'DELETE', '/monthly-plan/lines/l2')).toHaveLength(1))
    expect(confirm.mock.calls[0][0]).toContain('histórico será preservado')
  })

  it('copia o mês anterior somente depois de uma confirmação explícita e informa o resultado', async () => {
    const fetchMock = await open({ write: (url) => url.pathname.endsWith('/copy') ? json({ fromCompetence: '2026-09', toCompetence: '2026-10', linesCopied: 3, linesSkipped: 1, recalculatedHourlyLines: ['x'] }) : undefined })

    fireEvent.click(screen.getByRole('button', { name: 'Copiar mês anterior' }))
    const dialog = screen.getByRole('dialog', { name: /Copiar planejamento de/ })
    expect(text(dialog)).toContain('não são copiados')
    expect(calls(fetchMock, 'POST', '/monthly-plan/copy')).toHaveLength(0)
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirmar cópia' }))

    await waitFor(() => expect(calls(fetchMock, 'POST', '/monthly-plan/copy')).toHaveLength(1))
    const sent = bodyOf(calls(fetchMock, 'POST', '/monthly-plan/copy')[0])
    expect(sent.confirm).toBe(true)
    expect(sent.toCompetence).toMatch(/^\d{4}-\d{2}$/)
    expect(sent.fromCompetence < sent.toCompetence).toBe(true)
    const notice = await screen.findByText(/Planejamento copiado: 3 linha\(s\); 1 linha\(s\) não puderam/)
    expect(notice.textContent).toContain('1 receita(s) por hora')
  })

  it('cancelar a cópia não envia nada', async () => {
    const fetchMock = await open()
    fireEvent.click(screen.getByRole('button', { name: 'Copiar mês anterior' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Cancelar' }))

    expect(screen.queryByRole('dialog')).toBeNull()
    expect(calls(fetchMock, 'POST', '/monthly-plan/copy')).toHaveLength(0)
  })

  it('mostra o conflito da cópia (destino já planejado) sem fechar o diálogo', async () => {
    await open({ write: (url) => url.pathname.endsWith('/copy') ? json({ title: 'A competência de destino já tem linhas de planejamento; nada foi copiado.' }, 409) : undefined })
    fireEvent.click(screen.getByRole('button', { name: 'Copiar mês anterior' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirmar cópia' }))

    expect((await screen.findByRole('alert')).textContent).toContain('já tem linhas de planejamento')
    expect(screen.getByRole('dialog', { name: /Copiar planejamento de/ })).toBeTruthy()
  })

  it('consulta as alterações anteriores do mês e de um item', async () => {
    const entry: PlanHistoryEntry = { id: 'h1', competence: '2026-10', subject: 'Line', subjectId: 'l2', action: 'Revised', label: 'Aluguel', previousAmount: '1800.00', newAmount: '2000.00', note: 'Reajuste', userId: 'u', at: '2026-10-02T15:00:00Z' }
    const fetchMock = await open({ history: [entry] })

    fireEvent.click(within(screen.getByRole('row', { name: /Aluguel/ })).getByRole('button', { name: 'Histórico' }))

    const panel = await screen.findByRole('dialog', { name: /Histórico · Aluguel/ })
    await waitFor(() => expect(text(panel)).toContain('Revisada'))
    expect(text(panel)).toContain('R$ 1.800,00 → R$ 2.000,00')
    expect(text(panel)).toContain('Reajuste')
    const query = new URL(String(calls(fetchMock, 'GET', '/monthly-plan/history').at(-1)![0]), 'http://x').searchParams
    expect(query.get('subjectId')).toBe('l2')
    fireEvent.click(within(panel).getByRole('button', { name: 'Fechar' }))
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('planeja uma transferência entre contas sem tratá-la como receita ou despesa', async () => {
    const fetchMock = await open()
    fireEvent.click(screen.getByRole('button', { name: 'Planejar transferência' }))
    const form = screen.getByRole('dialog', { name: /Adicionar transferência prevista/ })
    expect(text(form)).toContain('não é receita nem despesa consolidada')

    fireEvent.change(within(form).getByLabelText('Descrição'), { target: { value: 'Pró-labore' } })
    fireEvent.change(within(form).getByLabelText('Conta de origem'), { target: { value: 'pj' } })
    fireEvent.change(within(form).getByLabelText('Conta de destino'), { target: { value: 'pj' } })
    fireEvent.change(within(form).getByLabelText('Valor planejado'), { target: { value: '4000' } })
    fireEvent.click(within(form).getByRole('button', { name: 'Salvar' }))
    expect((await within(form).findByRole('alert')).textContent).toContain('devem ser diferentes')
    fireEvent.change(within(form).getByLabelText('Conta de destino'), { target: { value: 'pf' } })
    fireEvent.click(within(form).getByRole('button', { name: 'Salvar' }))

    await waitFor(() => expect(calls(fetchMock, 'POST', '/monthly-plan/lines')).toHaveLength(1))
    expect(bodyOf(calls(fetchMock, 'POST', '/monthly-plan/lines')[0])).toMatchObject({ kind: 'Transfer', nature: null, accountId: 'pj', destinationAccountId: 'pf', categoryId: null, amount: '4000' })
  })

  it('cria a previsão a partir da linha de transferência e mostra a que já existe', async () => {
    const line = (id: string, expectedDate: string | null) => ({ ...monthlyPlan.lines[0], id, kind: 'Transfer' as const, nature: null, description: `Linha ${id}`, expectedDate, hourly: null })
    const account = { id: 'pj', name: 'PJ', financialScope: 'PJ', isActive: true }
    const forecast = { id: 'p1', sourceAccount: account, destinationAccount: account, amount: '400.00', dueDate: '2099-10-10', description: 'x', status: 'Planned', realizedTransferId: null, linkOrigin: null, candidates: [], planLineId: 'b' }
    const fetchMock = stub({ plan: { ...monthlyPlan, lines: [line('a', '2099-10-10'), line('b', '2099-10-11'), line('c', null)] } })
    const base = fetchMock.getMockImplementation()!
    fetchMock.mockImplementation((input, init = {}) => (init.method ?? 'GET') === 'GET' && String(input).includes('/planned-transfers?') ? json([forecast]) : base(input, init))
    render(<PlanningHub workspaceId="w" />)

    fireEvent.click(await screen.findByRole('button', { name: 'Criar previsão' }))
    expect(screen.getAllByText('Previsão de R$ 400,00: prevista').length).toBe(1)
    expect(screen.getAllByText('Informe a data esperada para criar a previsão.').length).toBe(1)
    await waitFor(() => expect(calls(fetchMock, 'POST', '/planned-transfers/from-plan-line/a')).toHaveLength(1))
  })
})

// Sem contas PJ e PF (ou em outra conta) a Projeção mostra só o já conhecido, com o risco e o planejado de cada mês.
describe('PlanningHub — projeção de uma conta', () => {
  const open = async (stubs: Stubs = {}) => {
    const fetchMock = stub(stubs)
    render(<PlanningHub workspaceId="w" />)
    await screen.findByRole('article', { name: 'Receitas: planejado, projetado e realizado' })
    fireEvent.click(screen.getByRole('tab', { name: 'Projeção financeira' }))
    await screen.findByRole('table')
    return fetchMock
  }
  const detail = (name: string) => { const button = screen.getByRole('button', { name }); if (button.getAttribute('aria-expanded') === 'false') fireEvent.click(button); return screen.getByRole('region', { name: `Detalhe de ${name}` }) }
  const value = (region: HTMLElement, label: string) => text(within(region).getByText(label, { selector: 'dt' }).nextElementSibling)
  const query = (fetchMock: ReturnType<typeof stub>) => new URL(String(calls(fetchMock, 'GET', '/monthly-plan/six-months').at(-1)?.[0]), 'http://x').searchParams

  it('mostra no detalhe do mês planejado, projetado, realizado, obrigações, cobertura e risco', async () => {
    const fetchMock = await open()
    expect(screen.queryByRole('radiogroup', { name: 'Cenário' })).toBeNull() // as metas são da conta PF
    const october = detail('Outubro de 2026')
    expect(value(october, 'Receitas planejadas')).toBe('R$ 7.500,50')
    expect(value(october, 'Obrigações conhecidas no mês')).toBe('R$ 300,00')
    const december = detail('Dezembro de 2026')
    expect(value(december, 'Receitas planejadas')).toBe('Não definido')
    expect(value(december, 'Despesas projetadas')).toBe('R$ 5.000,00')
    expect(value(december, 'Resultado projetado')).toBe('-R$ 5.000,00')
    expect(value(december, 'Cobertura das obrigações cadastradas')).toBe('Insuficiência projetada')
    expect(text(december)).toMatch(/Alto Risco do mês\. .*O saldo passa do limite do cheque especial\..*Despesa projetada acima da planejada/)
    const january = detail('Janeiro de 2027')
    expect(value(january, 'Cobertura dos dados')).toBe('Parcial')
    expect(text(january)).toContain('Parte das faturas dos cartões')
    expect(calls(fetchMock, 'GET', '/monthly-plan/six-months')).toHaveLength(1)
    expect(query(fetchMock).get('months')).toBe('6')
  })

  it('identifica os meses de maior risco e o que falta planejar, sem inventar receita ou despesa', async () => {
    await open()
    expect(text(screen.getByText(/Meses de maior risco/).closest('p'))).toMatch(/^Meses de maior risco: Dezembro de 2026\. Em 2 meses faltam dados/)
    const period = text(screen.getByText('Planejamento do período').closest('details'))
    expect(period).toContain('4 mês(es) sem planejamento')
    expect(period).toContain('nenhuma receita ou despesa é inventada')
    expect(period).toContain('O plano é meta')
    expect(screen.getAllByRole('note').some(note => text(note).startsWith('Projeção parcial'))).toBe(true)
  })

  it('consulta a conta, a competência inicial e o horizonte escolhidos', async () => {
    const fetchMock = await open()
    fireEvent.change(screen.getByLabelText('Conta do planejamento'), { target: { value: 'all' } })
    await waitFor(() => expect(query(fetchMock).get('scope')).toBe('all'))
    fireEvent.change(screen.getByLabelText('Competência inicial'), { target: { value: '2027-02' } })
    await waitFor(() => expect(query(fetchMock).get('from')).toBe('2027-02'))
    fireEvent.change(screen.getByLabelText('Horizonte'), { target: { value: '13' } })
    await waitFor(() => expect(query(fetchMock).get('months')).toBe('13'))
  })

  it('cada estado de cobertura tem o rótulo do veredito; sem limite cadastrado diz que faltam dados', async () => {
    const states = [['Covered', 'Low', []], ['CoveredWithCredit', 'Medium', ['UsesOverdraft']], ['Insufficient', 'High', ['BeyondOverdraftLimit']], ['Unavailable', 'Unknown', ['OverdraftLimitNotInformed']]] as const
    await open({ six: { ...sixMonths, months: sixMonths.months.map((month, i) => ({ ...month, risk: states[i % 4][1], riskReasons: [...states[i % 4][2]], coverage: { ...month.coverage, obligationsCoverage: states[i % 4][0], accountName: i === 2 ? 'Conta B' : null } })) } })
    expect([...document.querySelectorAll('.proj-months__row .monthly-plan__risk')].slice(0, 4).map(text)).toEqual(['Baixo', 'Médio', 'Alto', 'Indefinido'])
    const labels = ['Outubro de 2026', 'Novembro de 2026', 'Dezembro de 2026', 'Janeiro de 2027'].map(name => value(detail(name), 'Cobertura das obrigações cadastradas'))
    expect(labels).toEqual(['Compromissos cobertos', 'Depende de crédito', 'Insuficiência projetada', 'Dados insuficientes'])
    expect(text(detail('Dezembro de 2026'))).toContain('O saldo passa do limite do cheque especial. Conta: Conta B.')
    expect(text(detail('Janeiro de 2027'))).toContain('cadastre o limite em Configurações')
    expect(text(detail('Outubro de 2026'))).toContain('Nada sinaliza risco neste mês.')
  })

  it('sem nenhum risco informa isso claramente', async () => {
    await open({ six: { ...sixMonths, summary: { ...sixMonths.summary, highestRiskMonths: [], monthsWithRisk: 0 }, months: sixMonths.months.map(month => ({ ...month, risk: 'Low' as const, riskReasons: [] })) } })
    expect(screen.getByText('Nenhum mês com risco alto ou médio identificado.')).toBeTruthy()
  })
})

describe('PlanningHub — calendário de dias úteis e cenários', () => {
  it('mostra a contagem de dias úteis do backend e os dias cadastrados', async () => {
    stub()
    render(<WorkingCalendarView workspaceId="w" competence="2026-10" />)

    const counts = await screen.findByLabelText('Contagem de dias do mês')
    expect(text(counts)).toMatch(/Dias úteis\s*20/)
    expect(text(counts)).toContain('Dias de segunda a sexta22')
    const system = screen.getByRole('list', { name: 'Feriados do sistema' }); const own = screen.getByRole('list', { name: 'Dias cadastrados por você' })
    expect(text(system)).toContain('12/10/2026 · Nossa Senhora Aparecida')
    expect(within(system).queryByRole('button')).toBeNull() // feriado do sistema não se remove
    expect(text(own)).toContain('13/10/2026 · Dia não trabalhado · Ponte')
    expect(text(own)).toContain('Feriado repetido (já é feriado do sistema: não altera os dias úteis)')
    expect(text(screen.getByText(/É a mesma contagem da previsão de receita PJ/))).toContain('fora os feriados de São Paulo')
  })

  it('cadastra e remove um dia não trabalhado', async () => {
    vi.useFakeTimers({ toFake: ['Date'] }) // o campo Data é limitado ao mês corrente; fixa o mês em 2026-10 como nos dados simulados
    vi.setSystemTime(new Date('2026-10-20T12:00:00'))
    const fetchMock = stub()
    render(<WorkingCalendarView workspaceId="w" competence="2026-10" />)
    await screen.findByLabelText('Contagem de dias do mês')

    fireEvent.click(screen.getByRole('button', { name: 'Cadastrar dia' }))
    expect((await screen.findByRole('alert')).textContent).toContain('Informe a data')
    const form = screen.getByRole('form', { name: 'Cadastrar dia não trabalhado' })
    fireEvent.change(within(form).getByLabelText('Data'), { target: { value: '2026-10-15' } })
    fireEvent.change(within(form).getByLabelText('Tipo'), { target: { value: 'NonWorking' } })
    fireEvent.change(within(form).getByLabelText('Descrição'), { target: { value: 'Recesso' } })
    fireEvent.click(within(form).getByRole('button', { name: 'Cadastrar dia' }))
    await waitFor(() => expect(calls(fetchMock, 'POST', '/monthly-plan/non-working-days')).toHaveLength(1))
    expect(bodyOf(calls(fetchMock, 'POST', '/monthly-plan/non-working-days')[0])).toEqual({ date: '2026-10-15', kind: 'NonWorking', description: 'Recesso' })

    fireEvent.click(await screen.findByRole('button', { name: 'Remover Ponte' }))
    await waitFor(() => expect(calls(fetchMock, 'DELETE', '/monthly-plan/non-working-days/d1')).toHaveLength(1))
  })

  it('mantém os cenários de recuperação existentes numa aba do mesmo módulo', async () => {
    const fetchMock = vi.fn((input: string) => {
      const url = new URL(String(input), 'http://x')
      if (url.pathname.endsWith('/planning-scenarios')) return json([])
      if (url.pathname.endsWith('/accounts')) return json([])
      if (url.pathname.endsWith('/categories')) return json(categories)
      return json(monthlyPlan)
    })
    vi.stubGlobal('fetch', fetchMock)
    render(<PlanningHub workspaceId="w" />)
    await screen.findByRole('article', { name: 'Receitas: planejado, projetado e realizado' })

    fireEvent.click(screen.getByRole('tab', { name: 'Cenários configuráveis' }))

    expect(await screen.findByRole('heading', { name: 'Planejamento financeiro' })).toBeTruthy()
    expect(screen.getByLabelText('Conta do planejamento')).toBeTruthy()
  })

  it('envia somente as premissas da renegociação para a simulação da conta', async () => {
    const fetchMock = stub({ write: () => json({ kind: 'debt', from: '2026-12', asOf: '2026-11-28', scopeKind: 'account', accountName: 'Conta PF',
      newTotal: '205.00', currentTotal: '200.00', termMonths: 3, displayedMonths: 1, months: [{ competence: '2026-12', cashDelta: '15.00',
        baseClosing: '100.00', simulatedClosing: '115.00', baseOverdraftUsed: '0.00', simulatedOverdraftUsed: '0.00', complete: true }] }) })
    render(<FinancialSimulator workspaceId="w" competence="2026-12" scope={{ kind: 'account', accountId: 'pf' }} />)
    fireEvent.click(screen.getByText('Simular compra, redução de despesa ou renegociação'))
    fireEvent.change(screen.getByLabelText('Tipo de simulação'), { target: { value: 'debt' } })
    fireEvent.change(screen.getByLabelText('Nova parcela com juros e encargos recorrentes'), { target: { value: '60,00' } })
    fireEvent.change(screen.getByLabelText('Número de novas parcelas'), { target: { value: '3' } })
    fireEvent.change(screen.getByLabelText('Parcela atual'), { target: { value: '100,00' } })
    fireEvent.change(screen.getByLabelText('Parcelas atuais restantes'), { target: { value: '2' } })
    fireEvent.change(screen.getByLabelText('Entrada e encargos à vista'), { target: { value: '25,00' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Comparar com a base' }).closest('form')!)
    expect(text(await screen.findByRole('region', { name: 'Resultado da simulação' }))).toContain('R$ 115,00')
    const writes = fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST')
    expect(writes).toHaveLength(1)
    const [[url, request]] = writes
    expect(url).toContain('/monthly-plan/simulation?from=2026-12&scope=account&accountId=pf')
    expect(JSON.parse(String(request?.body))).toEqual({ kind: 'debt', amount: '60.00', months: 3, currentInstallment: '100.00', currentMonths: 2, upfront: '25.00' })
  })
})

describe('Valores exatos', () => {
  it('preserva centavos exatos de valores grandes, sem passar por ponto flutuante', async () => {
    await open({ plan: { ...monthlyPlan, planned: { ...monthlyPlan.planned, result: '29999999999999.97' } } })

    expect(text(screen.getByRole('article', { name: 'Resultado e reservas planejados' }))).toContain('R$ 29.999.999.999.999,97')
  })
})
