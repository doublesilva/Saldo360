import { useState } from 'react'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { Overview, type OverviewNavigation, type OverviewSection, type OverviewSelection } from './Overview'
import type { BankSource, CompositionItems, BudgetCardItem, BudgetCards, BudgetCategories, BudgetOutside, BudgetOutsideItem, BudgetCategoryLine, BudgetControl, DashboardOverview, ExpenseCategoryShare, ExpenseDistribution, FinancialDecision, OverviewIncomeCommitment } from '../../api/overview'
import type { PlanActualDashboard, PlanSync } from '../../api/planActual'
import type { SyncHealthState } from '../../api/syncHealth'
import type { OverdraftOutlook, SixMonthPlan } from '../../api/monthlyPlan'
import { todayInSaoPaulo } from '../../dates'
import { setValuesHidden } from '../../privacy'
import { planActual } from '../planActualFixtures'
import { sixMonths } from '../monthlyPlanFixtures'
import { projectionMonth } from '../projectionFixtures'
import { overview as baseOverview, monthlyResult } from './overviewFixtures'
import { decision, overdraftCost, verdict } from './decisionFixtures'
import { budgetControl, group } from './budgetControlFixtures'
import { categoryOptionsOf, chooseCategory } from '../categorySelectTesting'

type Overrides = { outlook?: OverdraftOutlook; balances?: unknown; classify?: Response; plan?: PlanActualDashboard | Response; overview?: DashboardOverview | Response; evolution?: SixMonthPlan | Response; all?: ExpenseDistribution | Response; budgetCards?: BudgetCards | Response; budgetOutside?: BudgetOutside | Response; budgetCategories?: BudgetCategories | Response; review?: unknown | Response; classification?: unknown | Response; compositionItems?: CompositionItems | Response }
const emptyReview = { items: [], total: 0, page: 1, pageSize: 25, counts: {} }
const emptyClassification = { kind: 'category', from: null, to: null, wholeBudget: true, items: [], total: 0, page: 1, pageSize: 25, unclassifiableCount: 0 }
let calls: string[] = []

const share = (categoryId: string | null, name: string, amount: string, percentage: string | null, kind: ExpenseCategoryShare['kind'] = 'Category', categoryCount = 1, gross = amount): ExpenseCategoryShare =>
  ({ categoryId, name, amount, percentage, kind, categoryCount, gross })
const distribution = (over: Partial<ExpenseDistribution> = {}): ExpenseDistribution => ({
  state: 'Complete', competence: '2026-10', total: '1200.00', reference: '1200.00', reasons: [],
  categories: [share('h', 'Moradia', '700.00', '58.3'), share('f', 'Alimentação', '300.00', '25.0'), share(null, 'Sem categoria', '200.00', '16.7', 'Uncategorized', 0)], categoryCount: 2, gross: '1200.00', adjustments: '0.00', reconciliation: null,
  ...over,
})
const cardItem = (over: Partial<BudgetCardItem> = {}): BudgetCardItem => ({ cardId: 'k1', name: 'Nubank', projected: '3000.00', confirmed: '2000.00', pendingKnown: '500.00', estimated: '500.00', invoiceState: 'Open',
  closing: '2026-10-25', due: '2026-11-02', datesEstimated: false, quality: 'Projected', paymentState: 'Unpaid', ...over })
const outsideItem = (over: Partial<BudgetOutsideItem> = {}): BudgetOutsideItem => ({ key: 'Transaction:1', date: '2026-10-05', description: 'Luz', category: 'Serviços', account: 'Conta', amount: '200.00', state: 'Realized', ...over })
const budgetOutside = (over: Partial<BudgetOutside> = {}): BudgetOutside => ({ state: 'Complete', competence: '2026-10', total: '4000.00', realized: '2500.00', committed: '1500.00', official: '4000.00',
  items: [outsideItem({ amount: '2500.00', description: 'Aluguel' }), outsideItem({ key: 'RecurrenceOccurrence:2', date: '2026-10-24', description: 'Parcela do carro', category: 'Financiamento', amount: '1180.00', state: 'Pending' }),
    outsideItem({ key: 'PendingBank:3', date: '2026-10-15', description: 'Boleto Zaffari', category: null, amount: '320.00', state: 'BankScheduled' })], reasons: [], ...over })
const budgetCards = (over: Partial<BudgetCards> = {}): BudgetCards => ({ state: 'Complete', competence: '2026-10', total: '3500.00', allocated: '3000.00', foodApplied: '500.00', foodReserve: '2000.00', official: '3500.00',
  cards: [cardItem()], reasons: [], ...over })
const line = (name: string, projected: string, over: Partial<BudgetCategoryLine> = {}): BudgetCategoryLine => ({ categoryId: name, name, kind: 'Category', categoryCount: 1, realized: projected, committed: '0.00', estimated: '0.00', projected,
  children: [], sources: [{ group: 'Payment', key: 'Cards', amount: '0.00' }, { group: 'Payment', key: 'Bank', amount: projected }, { group: 'Nature', key: 'Variable', amount: projected }], ...over })
const budgetCategories = (over: Partial<BudgetCategories> = {}): BudgetCategories => ({ state: 'Complete', competence: '2026-10', scope: 'PF', target: '12500.00', realized: '5000.00', committed: '1500.00', estimated: '1000.00', projected: '7500.00',
  categories: [line('Moradia', '3500.00', { realized: '3000.00', committed: '500.00', children: [{ categoryId: 'r', name: 'Aluguel', projected: '3000.00' }, { categoryId: 'm', name: 'Moradia', projected: '500.00' }] }), line('Alimentação', '2200.00'), line('Transporte', '800.00')],
  allCategories: [line('Moradia', '3500.00'), line('Alimentação', '2200.00'), line('Transporte', '800.00'), line('Lazer', '100.00')], categoryCount: 4,
  unallocatedRealized: '0.00', unallocatedCommitted: '0.00', unallocatedEstimated: '1000.00', reasons: [], ...over })
const compositionItems = (over: Partial<CompositionItems> = {}): CompositionItems => ({ state: 'Complete', competence: '2026-10', code: 'BankExpenses', total: '300.00', official: '300.00', reasons: [],
  items: [{ key: 'Transaction:1', date: '2026-10-05', description: 'Aluguel', category: 'Moradia', account: 'Conta', amount: '350.00', kind: 'Expense' },
    { key: 'Transaction:2', date: '2026-10-09', description: 'Devolução do aluguel', category: null, account: 'Conta', amount: '-50.00', kind: 'Refund' }], ...over })
const withSummary = (over: Partial<DashboardOverview> = {}): DashboardOverview => ({ ...baseOverview, decision: decision(), budgetControl: budgetControl(), pfBudgetControl: budgetControl({ scopeKind: 'pf' }), expenseDistribution: distribution(), monthlyResult, ...over })
const overview = withSummary()
const answer = (value: unknown) => value instanceof Response ? value.clone() : new Response(JSON.stringify(value), { status: 200, headers: { 'Content-Type': 'application/json' } })
function mockApi(overrides: Overrides = {}) {
  calls = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    calls.push(init?.method && init.method !== 'GET' ? `${init.method} ${url}` : url)
    if (url === '/auth/csrf') return answer({ token: 'csrf' })
    if (url.endsWith('/categories')) return answer([{ id: 'c-sal', name: 'Salário', type: 'Income', isActive: true, parentId: null }, { id: 'c-mer', name: 'Mercado', type: 'Expense', isActive: true, parentId: null }])
    if (url.endsWith('/net-worth/summary')) return answer({ asOf: '2026-10-15', state: 'Partial', net: '26700.00' })
    if (url.includes('/transactions/') && url.endsWith('/category') && init?.method === 'PUT') return overrides.classify ?? answer({ id: 'r2' })
    if (url.includes('/financial-dashboard/plan-actual')) return answer(overrides.plan ?? planActual)
    if (url.includes('/financial-dashboard/overview')) return answer(overrides.overview ?? overview)
    if (url.includes('/financial-dashboard/budget-categories')) return answer(overrides.budgetCategories ?? budgetCategories())
    if (url.includes('/financial-dashboard/budget-cards')) return answer(overrides.budgetCards ?? budgetCards())
    if (url.includes('/financial-dashboard/budget-outside')) return answer(overrides.budgetOutside ?? budgetOutside())
    if (url.includes('/financial-dashboard/composition-items')) return answer(overrides.compositionItems ?? compositionItems())
    if (url.includes('/financial-dashboard/expense-distribution')) return answer(overrides.all ?? distribution())
    if (url.includes('/monthly-plan/six-months')) return answer(overrides.evolution ?? sixMonths)
    if (url.includes('/monthly-plan/overdraft-outlook')) return overrides.outlook ? answer(overrides.outlook) : new Response('{}', { status: 404 })
    if (url.includes('/financial-calendar/balances')) return overrides.balances ? answer(overrides.balances) : new Response('{}', { status: 404 })
    if (url.includes('/pluggy-integration/review')) return answer(overrides.review ?? emptyReview)
    if (url.includes('/pluggy-integration/classification-review')) return answer(overrides.classification ?? emptyClassification)
    return new Response('{}', { status: 404 })
  }))
}

const navigations: { section: OverviewSection; context?: OverviewNavigation }[] = []
function Harness({ initial = '2026-10' }: { initial?: string }) {
  const [selection, setSelection] = useState<OverviewSelection>({ competence: initial, scope: { kind: 'primary' } })
  return <Overview workspaceId="w" selection={selection} onSelectionChange={setSelection} onNavigate={(section, context) => { navigations.push({ section, context }) }} />
}
const renderPage = (initial?: string) => render(<Harness initial={initial} />)
const HINT = ': ver despesas por categoria▾'
const plain = (value: string | null | undefined) => (value ?? '').replace(/[\u00a0\u202f]/g, ' ')
const text = (element: Element | null) => plain(element?.textContent)
/** Texto da linha do orçamento sem a composição (realizado, comprometido, estimado), que tem asserções próprias. */
const summary = (element: Element) => { const copy = element.cloneNode(true) as Element; copy.querySelectorAll('.ov-goal-row__parts').forEach(parts => parts.remove()); return text(copy) }
const title = (heading: Element) => [...heading.childNodes].filter(node => node.nodeType === Node.TEXT_NODE).map(node => node.textContent).join('').trim()
const card = (name: string) => screen.getByRole('region', { name })
/** Abre o sino e devolve o painel com a lista completa de avisos (a página mostra só os dois primeiros). */
const openBell = async (from: HTMLElement) => { fireEvent.click(await within(from).findByRole('button', { name: /Ver todas as \d+ ações no sino/ })); return screen.getByRole('dialog', { name: 'Todos os avisos' }) }
const findCard = (name: string) => screen.findByRole('region', { name })
const openQuality = async () => { fireEvent.click(await screen.findByRole('button', { name: /^Banco sincronizado|^Sem integração|^Sincronização (bancária|mais antiga)|^Sem sincronização|^\d+ de \d+ contas sincronizadas/ })); return screen.getByRole('dialog', { name: 'Qualidade dos dados' }) }
/** Resumo do orçamento: só no celular; no computador o orçamento aparece uma vez, em "Orçamento mensal". */
const budgetTop = () => card('Orçamento PF')
const phone = () => vi.stubGlobal('matchMedia', () => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }))
const movement = () => card('Resultado orçamentário')
const plan = (changes: Partial<PlanActualDashboard>): PlanActualDashboard => ({ ...planActual, ...changes })
const control = (changes: Partial<BudgetControl>) => withSummary({ pfBudgetControl: budgetControl({ scopeKind: 'pf', ...changes }) })
const withDecision = (changes: Partial<FinancialDecision>) => withSummary({ decision: decision(changes) })
const loaded = () => screen.findAllByText('-R$ 1.000,00')
const overdraftPlan = (changes: Partial<PlanActualDashboard['overdraft']> = {}) => plan({ overdraft: {
  ...planActual.overdraft, eligible: true, state: 'Complete', usedAtStart: '3000.00', usedLatest: '1000.00', effectiveRecovery: '2000.00', projectedRecovery: '2600.00', contractedLimit: '5000.00', ...changes,
} })

beforeEach(() => { navigations.length = 0 })
afterEach(() => { cleanup(); vi.unstubAllGlobals() })

const accountOverdraft = {
  accountId: 'a1', name: 'Conta de teste', state: 'Complete', contractedLimit: '5000.00',
  usedLatest: '1200.00', observedAt: '2026-10-12T11:00:00Z', observedAsOf: '2026-10-12',
  usedAtStart: null, startAsOf: null, startApproximate: false, effectiveRecovery: null, direction: null,
  fullyRecovered: false, projectedUsedAtEnd: '1800.00', projectedRecovery: null,
  projectedRecoveryFromNow: null, projectedBalanceAtEnd: '-1800.00', exceedsLimit: false, reasons: [],
}

it('mostra o cheque especial entre as ações ao lado do resumo e abre a recuperação no mesmo recorte', async () => {
  mockApi({ plan: overdraftPlan({ accounts: [accountOverdraft] }) })
  renderPage()
  const actions = await screen.findByRole('region', { name: 'Próximas ações' })
  const first = await within(actions).findByText('Cheque especial em uso · Conta de teste')
  const item = first.closest('li')!
  expect(text(item)).toContain('R$ 1.200,00 utilizados na posição de 12/10/2026')
  expect(text(item)).toContain('Prioridade alta')
  expect(actions.parentElement).toBe(card('Resumo do mês').parentElement)
  expect(screen.queryByRole('region', { name: 'Situação do cheque especial' })).toBeNull() // um único ponto de entrada
  fireEvent.click(within(item).getByRole('button', { name: /Ver recuperação$/ }))
  expect(navigations.at(-1)).toEqual({
    section: 'planning',
    context: { planningTab: 'projection', competence: '2026-10', recoveryScope: { kind: 'account', accountId: 'a1' } },
  })
})

it('distingue risco projetado de uso observado e preserva ausência de observação', async () => {
  mockApi({ plan: overdraftPlan({ accounts: [
    { ...accountOverdraft, usedLatest: '0.00' },
    { ...accountOverdraft, accountId: 'a2', name: 'Outra conta', state: 'Unavailable', observedAt: null, observedAsOf: null, projectedUsedAtEnd: null },
  ] }) })
  renderPage()
  const actions = await screen.findByRole('region', { name: 'Próximas ações' })
  const all = await openBell(actions)
  expect(text(all)).toContain('Risco projetado de uso do cheque especial · Conta de teste')
  expect(text(all)).toContain('Posição do cheque especial indisponível · Outra conta')
  expect(text(all)).not.toContain('Cheque especial em uso')
})

describe('Visão Geral — composição do dashboard Folio', () => {
  it('abre pela situação do mês; depois indicadores, evolução do saldo, movimentação e ações; o orçamento aparece uma vez; depois orçamento e evolução; as conferências ficam no nível Investigar, no fim', async () => {
    mockApi(); renderPage()
    await loaded()
    expect(screen.getByRole('heading', { level: 2 }).textContent).toContain('Outubro de 2026')
    // O guia e a recuperação têm consultas próprias: um entra e a outra sai depois do resumo. Vale a composição final.
    await waitFor(() => expect(screen.getAllByRole('heading', { level: 3 }).map(title)).toEqual([
      'Situação do mês', 'Resumo do mês', 'Evolução do saldo', 'Resultado orçamentário', 'Próximas ações', 'O que mudou', 'Configure seu orçamento', 'Orçamento mensal', 'Evolução financeira', 'Últimos lançamentos', 'Contas', 'Próximos compromissos', 'Objetivos',
      'Investigar', 'Fluxo de caixa PF e PJ', 'Resultado do mês', 'Composição do fluxo de caixa',
    ]))
    const order = ['Situação do mês', 'Resumo do mês', 'Próximas ações', 'Orçamento mensal', 'Evolução financeira', 'Investigar', 'Fluxo de caixa PF e PJ', 'Resultado do mês', 'Composição do fluxo de caixa', 'Saldo e cheque especial'].map(name => document.body.innerHTML.indexOf(name))
    expect(order.every((index, position) => index > 0 && (position === 0 || index > order[position - 1]))).toBe(true)
    expect(within(screen.getByRole('complementary', { name: 'Contas, compromissos e objetivos' })).getAllByRole('heading').map(title)).toEqual(['Contas', 'Próximos compromissos', 'Objetivos'])
  })

  it('os painéis antigos não existem, nem escondidos em expansões', async () => {
    mockApi(); renderPage()
    await loaded()
    for (const legacy of ['Minha situação financeira', 'Meu orçamento', 'Minha recuperação financeira', 'Onde preciso agir', 'Análises detalhadas', 'Fluxo de caixa completo',
      'Vou conseguir pagar minhas contas?', 'Margem segura para gastar à vista', 'Compromissos restantes', 'Recuperação detalhada', 'Receitas e despesas por competência']) expect(screen.queryByText(legacy)).toBeNull()
    await screen.findByText('Ver valores em tabela') // a evolução chega depois da Visão Geral
    const details = [...document.querySelectorAll('details')]
    expect(details.map(detail => text(detail.querySelector('summary')))).toEqual(expect.arrayContaining(['Consultar fluxo de caixa PF e PJ', 'Saúde financeira e disponibilidade', 'Base da disponibilidade', 'Premissas da recuperação', 'Planejar patrimônio e renda independente', 'Conciliação do caixa', 'Do saldo observado ao fechamento projetado', 'Entradas · previstas no mês' + 'R$ 2.450,00', 'Saídas · previstas no mês' + 'R$ 1.500,00', 'Ver valores em tabela']))
    expect(details.every(detail => !detail.open)).toBe(true) // o resumo é o topo; o resto começa recolhido
  })

  it('FINUX-66: o patrimônio só é lido quando a Saúde financeira abre, mostra o total do servidor e leva à aba Patrimônio', async () => {
    mockApi(); renderPage()
    await loaded()
    expect(calls.some(url => url.includes('/net-worth'))).toBe(false)
    fireEvent.click(screen.getByText('Saúde financeira e disponibilidade'))
    const card = screen.getByRole('heading', { name: 'Patrimônio líquido' }).closest('article')!
    await waitFor(() => expect(text(card)).toContain('R$ 26.700,00Parcial: falta alguma informação'))
    expect(calls.filter(url => url.includes('/net-worth'))).toHaveLength(1)
    fireEvent.click(within(card).getByRole('button', { name: 'Ver patrimônio ›' }))
    expect(navigations.at(-1)).toEqual({ section: 'goals', context: { goalsTab: 'netWorth' } })
  })

  it('FINUX-34/54: a situação do mês, no topo do computador, usa o veredito do servidor, inclusive a dependência da receita estimada e a qualidade', async () => {
    mockApi({ overview: withDecision({ verdict: verdict({ state: 'CoveredWithCredit', cause: 'DependsOnInferredIncome', quality: 'Preliminary', withoutInferredState: 'Insufficient',
      withoutInferredCriticalDate: '2026-11-25', withoutInferredDeficit: '300.00' }) }) }); renderPage()
    await loaded()
    const verdictCard = card('Situação do mês')
    expect(text(verdictCard)).toContain('Depende de crédito e de receita estimada')
    expect(text(verdictCard)).toContain('Sem a receita estimada, o limite do cheque especial não cobre a partir de 25/11/2026 (faltariam R$ 300,00).')
    expect(text(verdictCard)).toContain('Preliminar')
    expect(verdictCard.querySelector('details')).toBeNull() // a resposta não depende de abrir nada
    fireEvent.click(within(verdictCard).getByRole('button', { name: 'Ver na Agenda ›' }))
    expect(navigations.at(-1)).toMatchObject({ section: 'calendar', context: { month: '2026-10' } })
  })

  it('FINUX-54: o que está na situação do mês não se repete no gráfico, na saúde financeira nem nas próximas ações, e continua no sino', async () => {
    mockApi({ overview: withDecision({ verdict: verdict({ state: 'CoveredWithCredit', cause: 'DependsOnInferredIncome' }), overdraftCost: overdraftCost() }) }); renderPage()
    await loaded()
    const verdictCard = card('Situação do mês')
    for (const label of ['Menor saldo previsto', 'Juros e IOF no mês', 'Disponível para gastar à vista']) expect(within(verdictCard).getByText(label)).toBeTruthy()
    expect(screen.queryByRole('article', { name: 'Menor saldo do mês' })).toBeNull()
    const health = document.querySelector('.ov-financial-health')!
    for (const repeated of ['Menor saldo projetado', 'Juros e IOF', 'Disponibilidade segura', 'Controle orçamentário', 'Depende de crédito']) expect(text(health)).not.toContain(repeated)
    const alerts = card('Próximas ações')
    await waitFor(() => expect(alerts.getAttribute('aria-busy')).toBeNull())
    expect(text(alerts)).not.toContain('Os pagamentos dependem')
    expect(text(await openBell(alerts))).toContain('Os pagamentos dependem do cheque especial e da receita estimada.')
  })

  it('FINUX-54: o excesso do orçamento aparece uma vez na página e continua no sino', async () => {
    const base = budgetControl()
    mockApi({ overview: control({ total: { ...base.total, projected: '15260.40', status: 'Exceeded', excess: '2760.40', margin: '0.00', projectedPercent: '122.1' } }) }); renderPage()
    await loaded()
    expect(text(document.body).split('R$ 2.760,40')).toHaveLength(2)
    expect(screen.queryByRole('region', { name: 'Orçamento PF' })).toBeNull()
    expect(text(await openBell(card('Próximas ações')))).toContain('Excesso de R$ 2.760,40 sobre a meta.')
  })

  it('FINUX-13: a reserva mostra quantos meses de despesas essenciais cobre e a ressalva da base incompleta', async () => {
    mockApi({ overview: withSummary({ essentials: { state: 'Partial', monthlyAverage: '1000.00', coverageMonths: '2.5', months: [], reasons: ['UncategorizedExpenses'] } }) }); renderPage()
    await loaded()
    const reserve = screen.getByRole('heading', { name: 'Reserva e proteção', hidden: true }).closest('article')!
    expect(text(reserve)).toContain('Despesas essenciais cobertas pela reserva2,5 meses')
    expect(text(reserve)).toContain('Média essencial de R$ 1.000,00 por mês')
    expect(text(reserve)).toContain('Há despesas sem categoria no período')
    fireEvent.click(within(reserve).getByText('Escolher despesas essenciais ›'))
    expect(navigations.at(-1)).toMatchObject({ section: 'categories' })
  })

  it('a Saúde financeira mostra a meta da reserva em meses e avisa quando vale o último valor salvo (FINUX-64)', async () => {
    const base = withSummary({})
    mockApi({ overview: { ...base, goals: { ...base.goals, emergencyFund: { goalId: 'g1', name: 'Reserva', allocated: '3000.00', target: '12000.00', targetMonths: 6, targetBasis: 'Saved' } } } }); renderPage()
    const reserve = (await screen.findByRole('heading', { name: 'Reserva e proteção', hidden: true })).closest('article')!
    expect(text(reserve)).toContain('Meta de 6 meses de despesa essencial: R$ 12.000,00')
    expect(text(reserve)).toContain('a meta usa o último valor salvo')
  })

  const commitment: OverviewIncomeCommitment = { state: 'Partial', percent: '32.5', committed: '1300.00', debts: '150.00', financing: '1000.00', cardInstallments: '150.00', monthlyIncome: '4000.00',
    incomeFrom: '2026-07', incomeThrough: '2026-09', sources: [{ kind: 'PjIncome', description: null, monthlyAmount: '3500.00' }, { kind: 'Payer', description: 'Aluguel recebido', monthlyAmount: '500.00' }], reasons: ['VariableIncome'] }
  const commitmentCard = () => screen.getByRole('heading', { name: 'Comprometimento da renda', hidden: true }).closest('article')!

  it('FINUX-40: o comprometimento da renda mostra o percentual, as partes, a base e a ressalva', async () => {
    mockApi({ overview: withSummary({ incomeCommitment: commitment }) }); renderPage()
    await loaded()
    for (const part of ['32,5%', 'Comprometido no mêsR$ 1.300,00', 'DívidasR$ 150,00', 'FinanciamentosR$ 1.000,00', 'Parcelas de cartãoR$ 150,00', 'Renda típica de R$ 4.000,00 por mês', 'de jul/26 a set/26',
      'Recebimentos da PJ, antes dos impostosR$ 3.500,00', 'Aluguel recebidoR$ 500,00', 'A renda variou muito']) expect(text(commitmentCard())).toContain(part)
    expect(within(commitmentCard()).getByRole('button', { name: 'Ver itens de comprometido no mês', hidden: true })).toBeTruthy()
  })

  it('FINUX-40: sem renda recorrente confiável o percentual fica indisponível, com o motivo, e o comprometido continua à vista', async () => {
    mockApi({ overview: withSummary({ incomeCommitment: { ...commitment, state: 'Unavailable', percent: null, monthlyIncome: null, sources: [], reasons: ['NoRecurringIncome'] } }) }); renderPage()
    await loaded()
    expect(text(commitmentCard())).toContain('IndisponívelNenhuma receita se repetiu')
    expect(text(commitmentCard())).toContain('Comprometido no mêsR$ 1.300,00')
    expect(text(commitmentCard())).not.toContain('Base da renda')
    expect(text(commitmentCard())).not.toContain('%')
  })

  it('FINUX-13: as cinco dimensões da saúde financeira têm valor ou o motivo de não ter', async () => {
    const base = decision()
    mockApi({ overview: withSummary({ essentials: { state: 'Unavailable', monthlyAverage: null, coverageMonths: null, months: [], reasons: ['NoEssentialCategories'] }, decision: {
      ...base, coverage: { ...base.coverage, minimumBalance: null, unavailableReason: 'BalanceUnavailable' }, safeMargin: { ...base.safeMargin, ownFundsAmount: null, reasons: ['BalanceUnavailable'] },
      recovery: { ...base.recovery, state: 'NotApplicable', reason: 'ConsolidatedScope', expectedClosingUsed: null } }, monthlyResult: { ...monthlyResult, periodKind: 'Past' } }) }); renderPage('2026-09')
    await loaded()
    const dimensions = [...document.querySelectorAll('.ov-financial-health__dimensions article')]
    expect(dimensions.map(d => text(d.querySelector('h5')))).toEqual(['Liquidez', 'Equilíbrio de caixa', 'Endividamento', 'Reserva e proteção', 'Comprometimento da renda', 'Patrimônio líquido'])
    const reasons = ['O saldo projetado não pôde ser calculado.', 'O saldo projetado não pôde ser calculado.', 'Calculado por conta: escolha uma conta para ver.', 'Marque em Categorias quais despesas são essenciais.', 'Os dados desta parte não puderam ser lidos agora.']
    // O patrimônio, a sexta, tem leitura própria ao abrir e teste próprio (FINUX-66).
    dimensions.slice(0, 5).forEach((d, index) => { expect(text(d)).toContain('Indisponível'); expect(text(d)).toContain(reasons[index]) })
  })

  it('FINUX-54: mês encerrado não mostra a situação do mês; a saúde financeira guarda os números', async () => {
    mockApi({ overview: withSummary({ monthlyResult: { ...monthlyResult, periodKind: 'Past' } }) }); renderPage('2026-09')
    await loaded()
    expect(screen.queryByRole('region', { name: 'Situação do mês' })).toBeNull()
    expect(text(document.querySelector('.ov-financial-health'))).toContain('Disponibilidade segura à vista')
  })

  it('cada indicador do resultado tem uma única representação e o saldo observado aparece nas duas seções pedidas', async () => {
    mockApi(); renderPage()
    await loaded()
    const result = card('Resultado do mês')
    expect(text(result.querySelector('.ov-card__head'))).toContain('01 a 31/10/2026') // o período, não só "10/2026"
    for (const kpi of ['Entradas de caixa', 'Saídas de caixa', 'Saldo bancário observado', 'Saldo projetado no fechamento']) expect(within(result).getAllByRole('article', { name: kpi })).toHaveLength(1)
    expect(screen.queryByText('Receitas do mês')).toBeNull(); expect(screen.queryByText('Despesas do mês')).toBeNull()
  })

  it('carrega o resumo, a visão geral e a evolução, uma vez cada', async () => {
    mockApi(); renderPage()
    await loaded()
    await screen.findByRole('img', { name: /Receitas e despesas de out\/26 a mar\/27/ })
    expect(calls.filter(url => url.includes('/plan-actual'))).toHaveLength(1)
    expect(calls.filter(url => url.includes('/financial-dashboard/overview'))).toHaveLength(1)
    expect(calls.filter(url => url.includes('/six-months'))).toHaveLength(1) // evolução e guia de configuração dividem a mesma leitura
    expect(calls.filter(url => url.includes('/six-months'))[0]).toContain('from=2026-07')
    expect(calls.some(url => url.includes('overdraft-recovery') || url.includes('/monthly-plan/projection'))).toBe(false)
  })

  it('só pede os seis meses depois que a Visão Geral responde, inclusive quando ela falha', async () => {
    const sixMonthCalls = () => calls.filter(url => url.includes('/six-months')).length
    for (const status of [200, 500]) {
      mockApi()
      const inner = globalThis.fetch
      let release = () => {}
      const gate = new Promise<void>(resolve => { release = resolve })
      vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        if (!String(input).includes('/financial-dashboard/overview')) return inner(input, init)
        await gate
        return status === 200 ? inner(input, init) : new Response('{}', { status })
      }))
      renderPage()
      await waitFor(() => expect(calls.some(url => url.includes('/pluggy-integration/review'))).toBe(true)) // as demais consultas não esperam
      expect(sixMonthCalls()).toBe(0)
      release()
      await screen.findByRole('img', { name: /Receitas e despesas de out\/26 a mar\/27/ })
      expect(sixMonthCalls()).toBe(1)
      cleanup()
    }
  })

  it('o guia de configuração aproveita a meta PF da Visão Geral e só a consulta à parte quando ela não vem', async () => {
    const now = new Date(); const current = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}`
    const summaryCalls = () => calls.filter(url => url.includes('/budget-summary')).length
    mockApi({ overview: withSummary({ pfBudgetControl: budgetControl({ scopeKind: 'pf', competence: current }) }) }); renderPage()
    await loaded()
    await screen.findByRole('img', { name: /Receitas e despesas de out\/26 a mar\/27/ })
    expect(summaryCalls()).toBe(0)
    cleanup()
    mockApi({ overview: withSummary({ pfBudgetControl: null }) }); renderPage()
    await loaded()
    await waitFor(() => expect(summaryCalls()).toBe(1))
  })

  it('usa o Plano × Realizado da própria Visão Geral quando o servidor o inclui', async () => {
    mockApi({ overview: { ...overview, planActual } }); renderPage()
    await loaded()
    expect(calls.filter(url => url.includes('/financial-dashboard/overview'))).toHaveLength(1)
    expect(calls.some(url => url.includes('/financial-dashboard/plan-actual'))).toBe(false)
  })

  it('mostra duas prioridades no mobile e mantém o fluxo detalhado recolhido', async () => {
    vi.stubGlobal('matchMedia', () => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }))
    mockApi(); renderPage()
    await loaded()
    const actions = card('Próximas ações')
    await waitFor(() => expect(within(actions).getAllByRole('listitem')).toHaveLength(2))
    expect(within(await openBell(actions)).getAllByRole('listitem').length).toBeGreaterThan(2)
    expect(screen.getByText('Consultar fluxo de caixa PF e PJ').closest('details')?.open).toBe(false)
    // FINUX-35: no celular a análise do mês é a visão padrão, sem nada a tocar; só o "Hoje" fica recolhido, na primeira linha.
    fireEvent.keyDown(window, { key: 'Escape' })
    const headings = screen.getAllByRole('heading', { level: 3 }).map(title)
    expect(headings.slice(0, 3)).toEqual(['Hoje', 'Resumo do mês', 'Próximas ações'])
    expect(card('Hoje').querySelector('details')!.open).toBe(false)
    for (const name of ['Resumo do mês', 'Próximas ações', 'Próximos compromissos', 'Últimos lançamentos']) expect(screen.getAllByRole('heading', { level: 3 }).find(heading => title(heading) === name)!.closest('details')).toBeNull()
    const firsts = ['Resumo do mês', 'Próximos compromissos', 'Últimos lançamentos', 'Orçamento mensal'].map(name => headings.indexOf(name))
    expect(firsts.every((index, position) => index >= 0 && (position === 0 || index > firsts[position - 1]))).toBe(true)
    for (const [summary, nested] of [['Orçamento e evolução', 'Orçamento mensal'], ['Contas e metas', 'Contas']]) {
      const disclosure = screen.getByText(summary).closest('details')!
      expect(disclosure.open).toBe(false)
      expect(within(disclosure).getAllByRole('heading').map(title)).toContain(nested)
    }
    expect(screen.queryByRole('complementary', { name: 'Contas, compromissos e metas' })).toBeNull()
  })

  it('enquanto os sinais carregam, "Próximas ações" já ocupa o lugar das duas ações, para não empurrar o que vem abaixo', async () => {
    vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => {})))
    renderPage()
    const actions = card('Próximas ações')
    expect(within(actions).getByRole('status').textContent).toBe('Verificando pontos de atenção')
    expect(actions.querySelectorAll('.ov-alerts__placeholder')).toHaveLength(2)
    cleanup(); mockApi(); renderPage()
    await waitFor(() => expect(within(card('Próximas ações')).getAllByRole('listitem')).toHaveLength(2))
    await waitFor(() => expect(card('Próximas ações').querySelector('.ov-alerts__loading')).toBeNull())
  })

  describe('FINUX-35: bloco "Hoje" no celular', () => {
    const mobile = () => vi.stubGlobal('matchMedia', () => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }))

    it('enquanto carrega reserva a composição do bloco pronto, sem valores nem atalhos', () => {
      mobile(); vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => {})))
      renderPage()
      const today = card('Hoje')
      expect(today.getAttribute('aria-busy')).toBe('true')
      expect(within(today).getByRole('status').textContent).toBe('Carregando a situação do mês')
      const placeholder = today.querySelector('.ov-today__loading')!
      expect(placeholder.getAttribute('aria-hidden')).toBe('true')
      expect(placeholder.querySelectorAll('.ov-today__part')).toHaveLength(4) // menor saldo, uso, saída e disponibilidade
      expect(text(placeholder)).toBe('')
      expect(within(today).queryByRole('button')).toBeNull()
    })
    const today = () => card('Hoje')

    it('diz o veredito, o menor saldo, o caminho do cheque especial e por que a disponibilidade não tem valor; recolhido, a linha e as ações mantêm o aviso', async () => {
      mobile(); const base = decision()
      mockApi({ overview: withDecision({
        verdict: verdict({ state: 'CoveredWithCredit', cause: 'UsesOverdraft', quality: 'Preliminary', qualityReasons: ['BalanceDivergentFromBank'], minimumBalance: '-10809.28', minimumDate: '2026-11-24',
          criticalDate: '2026-11-17', criticalDateKind: 'FirstNegative' }),
        coverage: { ...base.coverage, state: 'CoveredWithCredit', minimumBalance: '-10809.28', caveats: ['BalanceDivergentFromBank'] },
        recovery: { ...base.recovery, expectedClosingUsed: '10809.28', projectedExitDate: '2027-06-01' },
        safeMargin: { ...base.safeMargin, state: 'Preliminary', reasons: ['BalanceDivergentFromBank'], ownFundsAmount: null },
      }) }); renderPage()
      await waitFor(() => expect(text(today())).toContain('Depende de crédito'))
      expect(text(today())).toContain('Preliminar')
      expect(text(today())).toContain('Os pagamentos dependem do cheque especial.')
      expect(text(today())).toContain('Menor saldo previsto-R$ 10.809,2824 nov 2026')
      expect(text(today())).toContain('Uso do cheque especialHojeR$ 1.000,00No fechamentoR$ 10.809,28')
      // A saída vem da projeção de seis meses, lida à parte: pode chegar depois do veredito.
      await waitFor(() => expect(text(today())).toContain('Saída do cheque especialProjeção atualSó com o já conhecido01 jun 2027'))
      expect(text(today())).toContain('Disponível para gastar à vistaIndisponívelO saldo calculado diverge do saldo informado pelo banco.')
      // O "Hoje" fica recolhido: a linha dele diz o veredito, e as ações e o sino avisam sem precisar abri-lo.
      const details = today().querySelector('details')!
      expect(details.open).toBe(false)
      expect(text(details.querySelector('summary'))).toBe('HojeDepende de créditoPreliminar')
      await waitFor(() => expect(text(card('Próximas ações'))).toContain('Os pagamentos dependem do cheque especial'))
      fireEvent.click(screen.getByRole('button', { name: /^Avisos/ }))
      expect(text(screen.getByRole('dialog', { name: 'Todos os avisos' }))).toContain('Os pagamentos dependem do cheque especial')
      fireEvent.keyDown(window, { key: 'Escape' })
      fireEvent.click(within(today()).getByRole('button', { name: 'Simular' }))
      expect(navigations.at(-1)).toEqual({ section: 'planning', context: { planningTab: 'scenarios', competence: '2026-10' } })
      fireEvent.click(within(today()).getByRole('button', { name: 'Agenda ›' }))
      expect(navigations.at(-1)?.section).toBe('calendar')
    })

    it('sem cheque especial mostra o saldo de hoje e do fechamento; no consolidado cita a conta mais apertada e o motivo da disponibilidade', async () => {
      mobile(); const base = decision()
      const all = withDecision({
        context: { ...base.context, scopeKind: 'all', accountId: null, bankBalance: '2500.00', overdraftUsed: '0.00' },
        recovery: { ...base.recovery, expectedClosingUsed: '0.00' },
        coverage: { ...base.coverage, projectedClosing: '900.00' },
        safeMargin: { ...base.safeMargin, state: 'Unavailable', amount: null, reasons: ['ConsolidatedScope'], ownFundsAmount: null },
      })
      mockApi({ overview: { ...all, scopeKind: 'all', scopeAccountId: null } }); renderPage()
      await waitFor(() => expect(text(today())).toContain('Compromissos cobertos'))
      expect(text(today())).toContain('SaldoHojeR$ 2.500,00No fechamentoR$ 900,00'); expect(text(today())).not.toContain('Cheque especial')
      expect(text(today())).toContain('R$ 400,0020 nov 2026Itaú PF')
      expect(text(today())).toContain('IndisponívelCalculada por conta: escolha uma conta para ver.')
    })

    it('meta de recuperação pendente: a disponibilidade diz o que falta, sem pedir para registrá-la', async () => {
      mobile(); const base = decision()
      mockApi({ overview: withDecision({
        recovery: { ...base.recovery, state: 'Pending', reason: 'CardCoverageIncomplete', target: null, projectedRecovery: null, gapToTarget: null },
        safeMargin: { ...base.safeMargin, state: 'Unavailable', amount: null, reasons: ['RecoveryTargetUnavailable'], ownFundsAmount: null },
      }) }); renderPage()
      await waitFor(() => expect(text(today())).toContain('IndisponívelAlgumas faturas ainda são estimadas ou aguardam fechamento.'))
      expect(text(today())).not.toContain('registrar')
      cleanup(); mobile()
      mockApi({ overview: withDecision({
        recovery: { ...base.recovery, state: 'NotRegistered', reason: null, target: null, projectedRecovery: null, gapToTarget: null },
        safeMargin: { ...base.safeMargin, state: 'Unavailable', amount: null, reasons: ['RecoveryTargetUnavailable'], ownFundsAmount: null },
      }) }); renderPage()
      await waitFor(() => expect(text(today())).toContain('IndisponívelFalta registrar a meta de recuperação do cheque especial.'))
    })

    it('FINUX-37: mostra o custo do cheque especial no mês; sem a taxa, diz o que falta; sem uso, não mostra a linha', async () => {
      mobile(); mockApi({ overview: withDecision({ overdraftCost: overdraftCost() }) }); renderPage()
      await waitFor(() => expect(text(today())).toContain('Juros e IOF no mêsR$ 809,84 já debitados + R$ 43,31 estimados · próximo débito em 27/11/2026R$ 853,15'))
      cleanup(); mobile()
      mockApi({ overview: withDecision({ overdraftCost: overdraftCost({ state: 'RateNotInformed', total: null, interest: null, iof: null, debited: null, registered: null, estimated: null, nextDebitDate: null, accountsWithoutRate: ['Conta B'] }) }) }); renderPage()
      await waitFor(() => expect(text(today())).toContain('Para estimar, cadastre em Configurações a taxa e o dia do débito dos juros (Conta B).Não estimado'))
      cleanup(); mobile(); mockApi({ overview: withDecision({}) }); renderPage()
      await waitFor(() => expect(text(today())).toContain('Disponível para gastar à vista'))
      expect(text(today())).not.toContain('Juros e IOF')
    })

    it('com fundos próprios conferidos mostra o valor; sem decisão do servidor não conclui nada', async () => {
      mobile(); const base = decision()
      mockApi({ overview: withDecision({ safeMargin: { ...base.safeMargin, ownFundsAmount: '350.00' } }) }); renderPage()
      await waitFor(() => expect(text(today())).toContain('Disponível para gastar à vistaR$ 350,00'))
      cleanup(); mobile()
      mockApi({ overview: withSummary({ decision: null }) }); renderPage()
      await waitFor(() => expect(text(today())).toContain('Dados insuficientes'))
      expect(text(today())).not.toMatch(/R\$/)
    })

    it('no desktop o bloco "Hoje" não existe e o resumo vem logo após a situação do mês', async () => {
      mockApi(); renderPage()
      await loaded()
      expect(screen.queryByRole('region', { name: 'Hoje' })).toBeNull()
      expect(document.querySelector('.ov-today')).toBeNull()
      expect(screen.getAllByRole('heading', { level: 3 }).map(title).slice(0, 2)).toEqual(['Situação do mês', 'Resumo do mês'])
    })
  })

  it('no celular o cabeçalho reúne mês e conta, avisos e novo lançamento, e abre os campos sob demanda', async () => {
    vi.stubGlobal('matchMedia', () => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }))
    mockApi(); renderPage()
    await loaded()
    const context = screen.getByRole('button', { name: /Alterar mês e conta/ })
    expect(context.getAttribute('aria-expanded')).toBe('false')
    expect(screen.queryByLabelText('Conta ou consolidado')).toBeNull()
    expect(screen.getByRole('button', { name: /^Avisos/ })).toBeTruthy()
    fireEvent.click(context)
    const before = (screen.getByLabelText('Competência') as HTMLInputElement).value
    expect(screen.getByLabelText('Conta ou consolidado')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    expect((screen.getByLabelText('Competência') as HTMLInputElement).value).not.toBe(before)
    fireEvent.click(screen.getByRole('button', { name: 'Novo lançamento' }))
    expect(navigations.at(-1)).toEqual({ section: 'transactions', context: { newTransaction: true } })
  })

  it('expõe o diagnóstico parcial sob demanda e sinaliza projeção indisponível', async () => {
    mockApi({ overview: { ...overview, planActual: null, quality: {
      competence: '2026-10', scopeKind: 'primary', scopeAccountId: 'a', asOf: '2026-11-04', calculatedAt: '2026-11-04T12:00:00Z',
      blocks: { cashFlow: { state: 'Partial', reasons: ['OpeningBalanceUnavailable'] } },
    } } }); renderPage()
    await loaded()
    const projected = screen.getByRole('article', { name: 'Saldo bancário projetado' })
    expect(within(projected).getByText('Indisponível')).toBeTruthy()
    // Um selo único no cabeçalho conta os pontos parciais; os motivos abrem sob demanda.
    const badge = screen.getByRole('button', { name: /1 ponto parcial$/ })
    expect(badge.getAttribute('aria-expanded')).toBe('false')
    expect(screen.queryByText('Falta saldo inicial em pelo menos uma conta: ela não está somada.')).toBeNull()
    fireEvent.click(badge)
    const panel = screen.getByRole('dialog', { name: 'Qualidade dos dados' })
    expect(text(panel)).toContain('Fluxo de caixa'); expect(text(panel)).toContain('Parcial')
    expect(within(panel).getByText('Falta saldo inicial em pelo menos uma conta: ela não está somada.')).toBeTruthy()
    fireEvent.keyDown(window, { key: 'Escape' })
    expect(screen.queryByRole('dialog', { name: 'Qualidade dos dados' })).toBeNull()
  })

  it('sem pontos parciais, o selo diz quando o banco foi sincronizado e que os dados estão completos', async () => {
    mockApi({ overview: { ...overview, quality: { competence: '2026-10', scopeKind: 'primary', scopeAccountId: 'a', asOf: '2026-11-04', calculatedAt: '2026-11-04T12:00:00Z', blocks: {} } } }); renderPage()
    await loaded()
    expect(screen.getByRole('button', { name: /dados completos$/ }).className).not.toContain('--partial')
  })
})

describe('Visão Geral — resultado do mês', () => {
  const article = (name: string) => within(card('Resultado do mês')).getByRole('article', { name })

  it('mês corrente: destaca o resultado de caixa projetado, separa o realizado até hoje e o que ainda falta, e rotula cada fluxo', async () => {
    mockApi(); renderPage()
    await loaded()
    const result = card('Resultado do mês')
    expect(text(result)).toContain('Resultado de caixa projetado para o fechamento'); expect(text(result)).toContain('R$ 950,00'); expect(text(result)).toContain('▲ Positivo')
    expect(text(result)).toMatch(/Realizado até hoje-R\$ 450,00/); expect(text(result)).toMatch(/Ainda previsto no mêsR\$ 1\.400,00/)
    expect(text(article('Entradas de caixa'))).toBe('Entradas de caixaRealizadoR$ 450,00A receberR$ 2.000,00Previsto no mêsR$ 2.450,00')
    expect(text(article('Saídas de caixa'))).toBe('Saídas de caixaRealizadoR$ 900,00A pagarR$ 600,00Previsto no mêsR$ 1.500,00')
    expect(text(article('Saldo bancário observado'))).toContain('-R$ 1.000,00'); expect(text(article('Saldo bancário observado'))).toContain('Posição do banco em 04/11/2026'); expect(text(article('Saldo bancário observado'))).toContain('Saldo negativo')
    await waitFor(() => expect(text(article('Saldo projetado no fechamento'))).toContain('R$ 1.200,00'))
    expect(text(article('Saldo projetado no fechamento'))).toContain('Projeção: não é o saldo do banco')
  })

  it('o resultado orçamentário é outro número, com rótulo próprio, e não se confunde com o de caixa', async () => {
    mockApi(); renderPage()
    await loaded()
    const budget = within(card('Resultado do mês')).getByLabelText('Resultado orçamentário')
    expect(text(budget)).toContain('Resultado orçamentário (projetado): receitas menos consumo da competência'); expect(text(budget)).toContain('R$ 1.250,00')
    expect(text(budget)).toContain('Não é o resultado de caixa')
    await waitFor(() => expect(text(screen.getByRole('region', { name: /Evolução financeira/ }))).toContain('Resultado orçamentário de Outubro de 2026'))
  })

  it('mês encerrado destaca o fechamento realizado e não oferece ponte nem previsões; mês futuro não simula realizado', async () => {
    const past: typeof monthlyResult = { ...monthlyResult, periodKind: 'Past', highlight: 'Realized', status: 'Negative', result: { realized: '-300.00', pending: '0.00', projected: '-300.00' },
      inflows: { realized: '1000.00', pending: '0.00', projected: '1000.00' }, outflows: { realized: '1300.00', pending: '0.00', projected: '1300.00' }, bridge: { ...monthlyResult.bridge, state: 'Unavailable', reasons: ['ClosedMonth'] } }
    mockApi({ plan: plan({ periodKind: 'Past' }), overview: withSummary({ monthlyResult: past }) }); renderPage('2026-08')
    expect(await screen.findByText('Resultado de caixa do mês (realizado)')).toBeTruthy()
    const result = card('Resultado do mês')
    expect(text(result)).toContain('▼ Negativo'); expect(text(result)).toContain('-R$ 300,00'); expect(text(result)).toContain('Saldo no fechamento')
    expect(text(within(result).getByRole('article', { name: 'Entradas de caixa' }))).toBe('Entradas de caixaRealizadoR$ 1.000,00')
    expect(within(result).queryByText('Do saldo observado ao fechamento projetado')).toBeNull(); expect(screen.queryByRole('article', { name: 'Saldo projetado no fechamento' })).toBeNull()
    cleanup()
    const future: typeof monthlyResult = { ...monthlyResult, periodKind: 'Future', inflows: { realized: null, pending: '3000.00', projected: '3000.00' }, outflows: { realized: null, pending: '2000.00', projected: '2000.00' },
      result: { realized: null, pending: '1000.00', projected: '1000.00' }, budget: { ...monthlyResult.budget, realized: null } }
    mockApi({ plan: plan({ periodKind: 'Future' }), overview: withSummary({ monthlyResult: future }) }); renderPage('2026-12')
    expect(await screen.findByText('Resultado de caixa projetado')).toBeTruthy()
    expect(text(within(card('Resultado do mês')).getByRole('article', { name: 'Entradas de caixa' }))).toBe('Entradas de caixaA receberR$ 3.000,00Previsto no mêsR$ 3.000,00')
    expect(text(card('Resultado do mês'))).toContain('Mês futuro: só há projeção, nada foi realizado.'); expect(text(card('Resultado do mês'))).not.toContain('Realizado até hoje')
  })

  it('resultado negativo é dito em texto e com símbolo, sem depender da cor', async () => {
    mockApi({ overview: withSummary({ monthlyResult: { ...monthlyResult, status: 'Negative', result: { realized: '-450.00', pending: '-100.00', projected: '-550.00' } } }) }); renderPage()
    await loaded()
    expect(text(card('Resultado do mês'))).toContain('▼ Negativo'); expect(text(card('Resultado do mês'))).toContain('-R$ 550,00')
  })

  it('a ponte do saldo mostra o observado, as entradas e saídas depois da referência e o fechamento', async () => {
    mockApi(); renderPage()
    await loaded()
    const bridge = card('Resultado do mês').querySelector('details.ov-bridge') as HTMLElement
    expect(text(bridge)).toContain('Saldo observado em 04/11/2026-R$ 1.000,00'); expect(text(bridge)).toContain('+ Entradas até o fechamentoR$ 2.000,00')
    expect(text(bridge)).toContain('− Saídas até o fechamentoR$ 600,00'); expect(text(bridge)).toContain('Saldo projetado no fechamentoR$ 400,00')
    expect(text(bridge)).not.toContain('Diferença não explicada')
  })

  it('a conciliação mostra cada conta na própria data e explica a diferença com o débito pendente', async () => {
    const byAccount = [
      { accountId: 'a', name: 'Conta A', cutoffDate: '2026-10-15', bank: '-1080.00', calculated: '-1000.00', difference: '-80.00', explainedByPending: { description: 'JUROS LIMITE', date: '2026-10-15', amount: '80.00' } },
      { accountId: 'b', name: 'Conta B', cutoffDate: '2026-10-14', bank: '500.00', calculated: '500.00', difference: '0.00', explainedByPending: null },
      { accountId: 'c', name: 'Conta C', cutoffDate: '2026-10-14', bank: '510.00', calculated: '500.00', difference: '10.00', explainedByPending: null },
    ]
    mockApi({ overview: withSummary({ cashFlow: { reconciliation: { status: 'Divergent', bank: '-70.00', calculated: '0.00', difference: '-70.00', cutoffDate: null, reasons: [], accounts: [], byAccount } } as unknown as DashboardOverview['cashFlow'] }) }); renderPage()
    await loaded()
    const items = Array.from(document.querySelectorAll('.ov-reconciliation li')).map(item => text(item as HTMLElement))
    expect(items).toHaveLength(3)
    expect(items[0]).toContain('Posição de 15/10/2026'); expect(items[0]).toContain('Diferença explicada'); expect(items[0]).toContain('“JUROS LIMITE”, de 15/10/2026, no valor de R$ 80,00')
    expect(items[1]).toContain('Posição de 14/10/2026'); expect(items[1]).toContain('Confere')
    expect(items[2]).toContain('Diferença em aberto'); expect(items[2]).not.toContain('pendente')
  })

  it('ponte que não fecha é parcial, mostra a diferença como está e não inventa ajuste', async () => {
    const partial = { ...monthlyResult, bridge: { ...monthlyResult.bridge, state: 'Partial' as const, unreconciled: '300.00', reasons: ['BridgeNotReconciled'] } }
    mockApi({ overview: withSummary({ monthlyResult: partial }) }); renderPage()
    await loaded()
    const bridge = card('Resultado do mês').querySelector('details.ov-bridge') as HTMLElement
    expect(text(bridge.querySelector('summary'))).toContain('Parcial'); expect(text(bridge)).toContain('Diferença não explicada pelos dadosR$ 300,00'); expect(text(bridge)).toContain('o que falta aparece como diferença não explicada')
    expect(text(bridge)).not.toMatch(/ajuste/i)
  })

  it('sem resultado do servidor, diz que está indisponível e não mostra R$ 0,00 nem composição inventada', async () => {
    mockApi({ overview: withSummary({ monthlyResult: null }) }); renderPage()
    await loaded()
    expect(text(card('Resultado do mês'))).toContain('O resultado do mês não está disponível agora'); expect(text(card('Resultado do mês'))).not.toContain('R$ 0,00')
    expect(text(card('Composição do fluxo de caixa'))).toContain('A composição não está disponível agora')
  })

  it('durante a carga mostra esqueletos neutros por seção, sem valores nem "Carregando…" em vermelho', async () => {
    vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => {})))
    renderPage()
    expect(card('Resultado do mês').querySelectorAll('.ov-skeleton').length).toBeGreaterThan(0)
    expect(card('Composição do fluxo de caixa').querySelectorAll('.ov-skeleton').length).toBeGreaterThan(0)
    expect(card('Saldo e cheque especial').querySelectorAll('.ov-skeleton').length).toBeGreaterThan(0)
    expect(document.body.textContent).not.toMatch(/R\$/); expect(card('Resultado do mês').getAttribute('aria-busy')).toBe('true')
    expect(document.querySelector('.ov-negative')).toBeNull()
  })

  it('ao trocar a competência não mostra o mês anterior: esqueleto até a resposta nova, e resposta atrasada de outro mês é descartada', async () => {
    const answers = new Map<string, (response: Response) => void>()
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/financial-dashboard/overview')) {
        if (url.includes('competence=2026-10')) return Promise.resolve(answer(overview))
        return new Promise<Response>(resolve => answers.set(url, resolve))
      }
      if (url.includes('/financial-dashboard/plan-actual')) return Promise.resolve(answer(planActual))
      if (url.includes('/monthly-plan/six-months')) return Promise.resolve(answer(sixMonths))
      return Promise.resolve(new Response('{}', { status: 404 }))
    }))
    renderPage()
    await loaded()
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    await waitFor(() => expect(answers.size).toBe(1))
    expect(card('Resultado do mês').querySelectorAll('.ov-skeleton').length).toBeGreaterThan(0)
    expect(text(card('Resultado do mês'))).not.toContain('R$ 950,00')
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    await waitFor(() => expect(answers.size).toBe(2))
    const [first, second] = [...answers.values()]
    first(answer(withSummary({ monthlyResult: { ...monthlyResult, result: { realized: null, pending: '1.00', projected: '777.00' } } })))
    await new Promise(resolve => setTimeout(resolve, 30))
    expect(text(card('Resultado do mês'))).not.toContain('R$ 777,00')
    second(answer(withSummary({ monthlyResult: { ...monthlyResult, result: { realized: null, pending: '1.00', projected: '555.00' } } })))
    await waitFor(() => expect(text(card('Resultado do mês'))).toContain('R$ 555,00'))
  })
})

describe('Visão Geral — composição do fluxo de caixa', () => {
  it('abre entradas e saídas nas partes, uma única vez cada, com o pagamento da fatura como saída e a fatura devida em Cartões', async () => {
    mockApi(); renderPage()
    await loaded()
    const composition = card('Composição do fluxo de caixa')
    const [inflows, outflows] = [...composition.querySelectorAll('details')]
    expect([...inflows.querySelectorAll('li')].map(li => text(li.querySelector('div')))).toEqual(['Receitas recebidasRealizado', 'Receitas previstas a receberPrevisto'])
    expect([...outflows.querySelectorAll('li')].map(li => text(li.querySelector('div')))).toEqual(['Despesas pagas pela contaRealizado', 'Faturas de cartão pagasRealizado', 'Faturas de cartão ainda devidasPrevisto'])
  })

  it('cada parte leva à origem: Lançamentos do mês e da conta, Agenda no mês ou Cartões', async () => {
    mockApi(); renderPage()
    await loaded()
    const composition = card('Composição do fluxo de caixa')
    fireEvent.click(within(composition).getAllByRole('button', { name: 'Ver nos Lançamentos ›' })[0])
    expect(navigations.at(-1)).toEqual({ section: 'transactions', context: { transactions: { from: '2026-10-01', to: '2026-10-31', accountId: 'pf' } } })
    fireEvent.click(within(composition).getAllByRole('button', { name: 'Ver na Agenda ›' })[0]); expect(navigations.at(-1)).toEqual({ section: 'calendar', context: { month: '2026-10', calendarAccount: 'pf' } })
    fireEvent.click(within(composition).getByRole('button', { name: 'Ver em Cartões ›' })); expect(navigations.at(-1)).toEqual({ section: 'cards', context: undefined })
  })

  it('cada parte abre os itens que a formam, com a soma conferida, e a lista só é buscada ao abrir', async () => {
    mockApi(); renderPage()
    await loaded()
    const composition = card('Composição do fluxo de caixa')
    expect(within(composition).getAllByRole('button', { name: /^Ver os itens de/ }).map(b => b.getAttribute('aria-label')))
      .toEqual(['Ver os itens de receitas recebidas', 'Ver os itens de receitas previstas a receber', 'Ver os itens de despesas pagas pela conta', 'Ver os itens de faturas de cartão pagas',
        'Ver os itens de faturas de cartão ainda devidas'])
    expect(calls.some(url => url.includes('composition-items'))).toBe(false)
    const toggle = within(composition).getByRole('button', { name: 'Ver os itens de despesas pagas pela conta' })
    fireEvent.click(toggle)
    const panel = await waitFor(() => { const found = document.getElementById(toggle.getAttribute('aria-controls')!); expect(found).not.toBeNull(); return found! })
    await waitFor(() => expect(text(panel)).toContain('Devolução do aluguel'))
    expect(toggle.getAttribute('aria-expanded')).toBe('true')
    expect(calls.find(url => url.includes('composition-items'))).toContain('code=BankExpenses')
    expect(calls.find(url => url.includes('composition-items'))).toContain('scope=primary')
    expect(text(panel)).toContain('Despesa · 05/10 · Moradia'); expect(text(panel)).toContain('Devolução · 09/10')
    expect(text(panel)).toContain('2 itens · soma'); expect(text(panel)).toContain('A soma confere com o valor da composição')
    fireEvent.click(within(composition).getByRole('button', { name: 'Ocultar os itens de despesas pagas pela conta' }))
    expect(document.getElementById('ov-composition-items-BankExpenses')).toBeNull()
  })

  it('numa parte prevista, o que é estimativa leva o selo e o aviso de que o valor pode mudar', async () => {
    mockApi({ compositionItems: compositionItems({ code: 'PendingCardInvoices', total: '600.00', official: '600.00', items: [
      { key: 'CardInvoice:1', date: '2026-10-15', description: 'Fatura Cartão PF · 2026-10', category: null, account: null, amount: '600.00', kind: 'CardInvoice', estimated: true }] }) })
    renderPage()
    await loaded()
    fireEvent.click(within(card('Composição do fluxo de caixa')).getByRole('button', { name: 'Ver os itens de faturas de cartão ainda devidas' }))
    const panel = await waitFor(() => { const found = document.getElementById('ov-composition-items-PendingCardInvoices'); expect(found).not.toBeNull(); return found! })
    await waitFor(() => expect(text(panel)).toContain('Fatura Cartão PF · 2026-10'))
    expect(calls.find(url => url.includes('composition-items'))).toContain('code=PendingCardInvoices')
    expect(panel.querySelector('.ov-compitems__tag')?.textContent).toBe('Estimado')
    expect(text(panel)).toContain('Fatura de cartão · 15/10'); expect(text(panel)).toContain('Inclui 1 estimativa: o valor pode mudar quando o dado real chegar.')
    // O atalho para a origem continua ao lado.
    expect(within(card('Composição do fluxo de caixa')).getByRole('button', { name: 'Ver em Cartões ›' })).toBeTruthy()
  })

  it('os indicadores do topo abrem os itens numa janela, com a soma conferida, e devolvem o foco ao fechar', async () => {
    mockApi({ compositionItems: compositionItems({ code: 'MinimumBalance', total: '400.00', official: '400.00', items: [
      { key: 'Balance:today', date: '2026-10-05', description: 'Saldo de hoje pelos lançamentos', category: null, account: 'Conta', amount: '1000.00', kind: 'StartingBalance' },
      { key: 'Planned:1', date: '2026-10-20', description: 'Aluguel', category: 'Moradia', account: 'Conta', amount: '-600.00', kind: 'Planned' }] }) })
    renderPage(); await loaded()
    expect(calls.some(url => url.includes('composition-items'))).toBe(false)
    const trigger = screen.getByRole('button', { name: 'Ver itens de menor saldo previsto' })
    fireEvent.click(trigger)
    const dialog = screen.getByRole('dialog', { name: 'Menor saldo previsto' })
    await waitFor(() => expect(text(dialog)).toContain('Aluguel'))
    expect(calls.find(url => url.includes('composition-items'))).toContain('code=MinimumBalance')
    expect(text(dialog)).toContain('Do saldo de hoje até o dia do menor saldo')
    expect(text(dialog)).toContain('Previsão · 20/10 · Moradia'); expect(text(dialog)).toContain('A soma confere com o valor do indicador')
    // O foco não sai da janela com Tab e volta ao botão com Esc.
    const close = within(dialog).getByRole('button', { name: 'Fechar' })
    const list = within(dialog).getByRole('group', { name: 'Itens' })
    list.focus(); fireEvent.keyDown(list, { key: 'Tab' }); expect(document.activeElement).toBe(close)
    fireEvent.keyDown(close, { key: 'Tab', shiftKey: true }); expect(document.activeElement).toBe(list)
    fireEvent.keyDown(close, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).toBeNull(); expect(document.activeElement).toBe(trigger)
  })

  it('indicador sem valor não oferece itens, e o mês futuro abre os previstos', async () => {
    const base = decision()
    mockApi({ overview: withSummary({ decision: decision({ safeMargin: { ...base.safeMargin, ownFundsAmount: null } }) }) }); renderPage(); await loaded()
    expect(screen.queryByRole('button', { name: 'Ver itens de disponível para gastar à vista' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Ver itens de consumo até hoje' }))
    await waitFor(() => expect(calls.find(url => url.includes('composition-items'))).toContain('code=Consumption'))
    cleanup()
    mockApi({ overview: withSummary({ monthlyResult: { ...monthlyResult, periodKind: 'Future', budget: { ...monthlyResult.budget, projectedIncome: '5000.00', projectedConsumption: '3000.00' } } }) }); renderPage(); await loaded()
    fireEvent.click(await screen.findByRole('button', { name: 'Ver itens de consumo previsto' }))
    await waitFor(() => expect(calls.find(url => url.includes('composition-items'))).toContain('code=ProjectedConsumption'))
  })

  it('uma diferença entre os itens e a parte aparece escrita, nunca escondida', async () => {
    mockApi({ compositionItems: compositionItems({ state: 'Partial', official: '320.00', reasons: ['UnexplainedDifference'] }) }); renderPage()
    await loaded()
    fireEvent.click(within(card('Composição do fluxo de caixa')).getByRole('button', { name: 'Ver os itens de despesas pagas pela conta' }))
    const panel = await waitFor(() => { const found = document.getElementById('ov-composition-items-BankExpenses'); expect(found).not.toBeNull(); return found! })
    await waitFor(() => expect(text(panel)).toContain('a diferença ainda não tem detalhamento'))
    expect(text(panel)).not.toContain('A soma confere')
  })

  it('no consolidado avisa que as transferências internas são neutras; numa conta mostra as transferências à parte', async () => {
    mockApi({ overview: withSummary({ scopeKind: 'all', scopeAccountId: null }) }); renderPage()
    await loaded()
    await waitFor(() => expect(text(card('Composição do fluxo de caixa'))).toContain('Transferências entre contas do consolidado são neutras'))
    cleanup()
    const withTransfers = { ...monthlyResult, transfersReceived: '900.00', transfersSent: '100.00', components: [...monthlyResult.components,
      { code: 'TransfersReceived', side: 'Inflow' as const, status: 'Realized' as const, amount: '900.00', target: 'Entries' as const }, { code: 'TransfersSent', side: 'Outflow' as const, status: 'Realized' as const, amount: '100.00', target: 'Entries' as const }] }
    mockApi({ overview: withSummary({ monthlyResult: withTransfers }) }); renderPage()
    await loaded()
    const composition = card('Composição do fluxo de caixa')
    expect(text(composition)).toContain('Transferências recebidas'); expect(text(composition)).toContain('Transferências enviadas'); expect(text(composition)).not.toContain('são neutras')
  })
})

describe('Visão Geral — cheque especial e recuperação no bloco do saldo', () => {
  it('conta sem cheque especial: o componente não ocupa espaço', async () => {
    mockApi(); renderPage()
    await loaded()
    expect(screen.queryByLabelText('Cheque especial')).toBeNull()
  })

  it('conta com limite: limite utilizado e contratado, recuperação do mês, meta e projeção, compactos e com acesso ao Planejamento', async () => {
    mockApi({ plan: overdraftPlan() }); renderPage()
    const overdraft = await screen.findByLabelText('Cheque especial')
    expect(text(overdraft)).toContain('R$ 1.000,00 de R$ 5.000,00')
    expect(plain(within(overdraft).getByRole('meter').getAttribute('aria-valuetext'))).toBe('R$ 1.000,00 de R$ 5.000,00')
    // Na conta, recuperação e meta vêm da decisão do servidor (meta fixada).
    expect(text(overdraft)).toMatch(/Recuperado no mês\s*R\$ 500,00/); expect(text(overdraft)).toMatch(/Meta do mês\s*R\$ 2\.500,00/); expect(text(overdraft)).toMatch(/Projetado\s*R\$ 1\.000,00/)
    fireEvent.click(within(overdraft).getByRole('button', { name: 'Recuperação no Planejamento ›' }))
    expect(navigations.at(-1)).toEqual({ section: 'planning', context: { planningTab: 'projection' } })
    await waitFor(() => expect(screen.queryByRole('region', { name: /recuperação/i })).toBeNull()) // sem uso previsto na projeção, o bloco do painel não existe
  })

  it('meta provisória é dita provisória e meta ausente não inventa valor', async () => {
    const base = decision()
    mockApi({ plan: overdraftPlan(), overview: withDecision({ recovery: { ...base.recovery, state: 'Provisional', targetFixedAt: null } }) }); renderPage()
    expect(text(await screen.findByLabelText('Cheque especial'))).toMatch(/Meta provisória\s*R\$ 2\.500,00/)
    cleanup()
    mockApi({ plan: overdraftPlan(), overview: withDecision({ recovery: { ...base.recovery, state: 'NotRegistered', target: null, projectedRecovery: null, gapToTarget: null } }) }); renderPage()
    const none = await screen.findByLabelText('Cheque especial')
    await waitFor(() => expect(text(none)).toContain('Meta não configurada'))
    expect(text(none)).toContain('Ainda não é possível calcular'); expect(text(none)).not.toMatch(/R\$ 0,00/)
  })

  it('recuperação negativa é apresentada como aumento da utilização do limite', async () => {
    const base = decision()
    mockApi({ plan: overdraftPlan(), overview: withDecision({ recovery: { ...base.recovery, effectiveRecovery: '-300.00', projectedRecovery: '-800.00' } }) }); renderPage()
    const overdraft = await screen.findByLabelText('Cheque especial')
    await waitFor(() => expect(text(overdraft)).toMatch(/Aumento da utilização\s*R\$ 300,00/))
    expect(text(overdraft)).toMatch(/Aumento projetado\s*R\$ 800,00/); expect(text(overdraft)).not.toContain('Recuperado no mês'); expect(text(overdraft)).not.toContain('-R$')
  })

  it('consolidado: valores somados conta a conta pelo servidor e meta acompanhada por conta', async () => {
    const base = decision()
    mockApi({ plan: { ...overdraftPlan({ usedLatest: '1800.00', contractedLimit: '8000.00' }), scope: { ...planActual.scope, kind: 'all', accountId: null, accountName: null } },
      overview: withDecision({ recovery: { ...base.recovery, state: 'NotApplicable', reason: 'ConsolidatedScope', target: null, effectiveRecovery: null, projectedRecovery: null } }) }); renderPage()
    const overdraft = await screen.findByLabelText('Cheque especial')
    expect(text(overdraft)).toContain('R$ 1.800,00 de R$ 8.000,00')
    await waitFor(() => expect(text(overdraft)).toMatch(/Recuperado no mês\s*R\$ 2\.000,00/))
    expect(text(overdraft)).toMatch(/Meta do mês\s*Por conta/); expect(text(overdraft)).toMatch(/Projetado\s*R\$ 2\.600,00/)
  })
})

describe('Visão Geral — orçamento mensal', () => {
  const row = (name: string) => within(card('Orçamento mensal')).getByRole('listitem', { name })

  it('meta total, cartões e fora dos cartões com percentual projetado, total previsto / meta e diferença do servidor', async () => {
    mockApi(); renderPage()
    const budget = await findCard('Orçamento mensal')
    await waitFor(() => expect(text(budget)).toContain('Meta total'))
    expect(text(budget)).toContain('Outubro de 2026 · Todas as contas PF')
    expect(summary(row('Meta total'))).toBe('Meta total: ver despesas por categoria▾60,0%R$ 7.500,00 / R$ 12.500,00R$ 5.000,00 abaixo da meta')
    expect(summary(row('Cartões de crédito'))).toBe('Cartões de crédito▾70,0%R$ 3.500,00 / R$ 5.000,00R$ 1.500,00 abaixo da meta')
    expect(summary(row('Despesas fora dos cartões'))).toBe('Despesas fora dos cartões▾53,3%R$ 4.000,00 / R$ 7.500,00R$ 3.500,00 abaixo da meta')
    // Total previsto vem pronto (efetivado + comprometido + estimado): o efetivado (R$ 5.000,00) não é somado de novo nem exibido à parte.
    expect(text(budget)).not.toContain('R$ 5.000,00 / ')
    expect(row('Meta total').className).toContain('ov-goal-row--within')
    fireEvent.click(within(budget).getByRole('button', { name: 'Ver detalhes ›' }))
    expect(navigations.at(-1)).toEqual({ section: 'budgets', context: { competence: '2026-10' } })
  })

  it('meta ultrapassada: vermelho, texto acima de 100% e barra limitada a 100%', async () => {
    mockApi({ overview: control({ cards: group('Cards', { projected: '5400.00', margin: '0.00', excess: '400.00', projectedPercent: '108.0', status: 'Exceeded' }) }) }); renderPage()
    await findCard('Orçamento mensal')
    const cards = await waitFor(() => row('Cartões de crédito'))
    expect(cards.className).toContain('ov-goal-row--over')
    expect(text(cards)).toContain('108,0%'); expect(text(cards)).toContain('R$ 400,00 acima da meta')
    const bar = within(cards).getByRole('progressbar'); expect(bar.style.getPropertyValue('--bar-whole')).toBe('5400.00') // a barra inteira é o projetado; a meta é o corte
    expect((bar.querySelector('.budget-bar__over') as HTMLElement).style.getPropertyValue('--bar-part')).toBe('5000.00')
  })

  it('meta igual a zero: sem percentual fictício e o gasto aparece acima da meta', async () => {
    mockApi({ overview: control({ outsideCards: group('OutsideCards', { target: '0.00', projected: '4000.00', margin: '0.00', excess: '4000.00', realizedPercent: null, projectedPercent: null, status: 'Exceeded' }) }) }); renderPage()
    await findCard('Orçamento mensal')
    const outside = await waitFor(() => row('Despesas fora dos cartões'))
    expect(summary(outside)).toBe('Despesas fora dos cartões▾—R$ 4.000,00 / R$ 0,00Meta zero · R$ 4.000,00 acima da meta')
  })

  it('competência sem meta: gastos visíveis, sem percentual nem meta zero, e acesso para configurar', async () => {
    const base = budgetControl()
    const none = { target: null, margin: null, excess: null, projectedPercent: null, realizedPercent: null, status: 'NoTarget' as const, state: 'TargetNotDefined' as const }
    mockApi({ overview: control({ state: 'TargetNotDefined', total: { ...base.total, targetDefined: false, target: null, margin: null, excess: null, projectedPercent: null, realizedPercent: null, status: 'NoTarget' },
      cards: group('Cards', none), outsideCards: group('OutsideCards', none) }) }); renderPage()
    const budget = await findCard('Orçamento mensal')
    await waitFor(() => expect(summary(row('Meta total'))).toBe('Meta total' + HINT + 'R$ 7.500,00Meta não configurada'))
    expect(summary(budget)).not.toMatch(/%/); expect(summary(budget)).not.toContain('R$ 0,00')
    fireEvent.click(within(budget).getByRole('button', { name: 'Configurar orçamento' }))
    expect(navigations.at(-1)).toEqual({ section: 'budgets', context: { competence: '2026-10' } })
  })

  it('meta herdada ou exceção do mês: a meta exibida é a efetiva que o servidor resolveu', async () => {
    const base = budgetControl()
    mockApi({ overview: control({ totalTargetOrigin: 'Customized', total: { ...base.total, target: '9000.00', margin: '1500.00', projectedPercent: '83.3' } }) }); renderPage()
    await findCard('Orçamento mensal')
    await waitFor(() => expect(summary(row('Meta total'))).toBe('Meta total: ver despesas por categoria▾83,3%R$ 7.500,00 / R$ 9.000,00R$ 1.500,00 abaixo da meta'))
  })

  it('meta complementar de despesas fixas: uma linha com o valor efetivo, sem barra nem soma', async () => {
    mockApi(); renderPage()
    const budget = await findCard('Orçamento mensal')
    await waitFor(() => expect(text(budget)).toContain('Meta complementar: despesas fixasR$ 600,00'))
    expect(within(budget).getAllByRole('progressbar')).toHaveLength(3)
    cleanup()
    mockApi({ overview: withSummary({ budget: { ...overview.budget, fixed: null } }) }); renderPage()
    await waitFor(() => expect(text(card('Orçamento mensal'))).toContain('Meta total'))
    expect(text(card('Orçamento mensal'))).not.toContain('Meta complementar')
  })

  it('o orçamento PF não depende da conta escolhida: mesma meta e mesmos valores com a conta PJ ou o consolidado, enquanto as categorias acompanham a conta', async () => {
    mockApi(); renderPage()
    await waitFor(() => expect(summary(row('Meta total'))).toContain('R$ 12.500,00'))
    await waitFor(() => expect(screen.getByLabelText('Conta ou consolidado').querySelector('option[value="account:pj"]')).not.toBeNull())
    fireEvent.change(screen.getByLabelText('Conta ou consolidado'), { target: { value: 'account:pj' } })
    await waitFor(() => expect(calls.some(url => url.includes('accountId=pj'))).toBe(true))
    await waitFor(() => expect(text(card('Orçamento mensal'))).toContain('Todas as contas PF'))
    expect(summary(row('Meta total'))).toContain('R$ 12.500,00')
  })

  it('meta total ausente: a meta de cartões continua comparável e nada é inventado para o resto', async () => {
    const base = budgetControl()
    mockApi({ overview: control({ state: 'TargetNotDefined', total: { ...base.total, targetDefined: false, target: null, margin: null, excess: null, projectedPercent: null, realizedPercent: null, status: 'NoTarget' },
      outsideCards: group('OutsideCards', { state: 'TargetNotDefined', target: null, margin: null, excess: null, projectedPercent: null, status: 'NoTarget' }) }) }); renderPage()
    await findCard('Orçamento mensal')
    await waitFor(() => expect(summary(row('Meta total'))).toBe('Meta total' + HINT + 'R$ 7.500,00Meta não configurada'))
    expect(summary(row('Cartões de crédito'))).toContain('70,0%'); expect(summary(row('Despesas fora dos cartões'))).toBe('Despesas fora dos cartões▾R$ 4.000,00Meta não configurada')
    expect(text(card('Orçamento mensal'))).not.toContain('R$ 12.500,00')
  })
})

describe('Visão Geral — accordion do orçamento mensal e previsão por categoria', () => {
  const totalToggle = () => within(card('Orçamento mensal')).getByRole('button', { name: /Meta total: ver despesas por categoria/ })
  const cardsToggle = () => within(card('Orçamento mensal')).getByRole('button', { name: /Cartões de crédito/ })
  const ready = async () => { renderPage(); return waitFor(() => totalToggle()) }

  it('os dois painéis começam recolhidos, sem consultas, e são mutuamente exclusivos; o resumo continua visível', async () => {
    mockApi(); const total = await ready()
    expect(total.getAttribute('aria-expanded')).toBe('false'); expect(cardsToggle().getAttribute('aria-expanded')).toBe('false')
    expect(calls.some(url => url.includes('/budget-categories') || url.includes('/budget-cards'))).toBe(false)
    fireEvent.click(total); expect(await screen.findByText('Previsão por categoria')).toBeTruthy()
    expect(total.getAttribute('aria-expanded')).toBe('true')
    fireEvent.click(cardsToggle()); expect(await screen.findByText(/Faturas de outubro/)).toBeTruthy()
    expect(total.getAttribute('aria-expanded')).toBe('false'); expect(screen.queryByText('Previsão por categoria')).toBeNull() // abrir cartões recolhe categorias
    fireEvent.click(total); expect(await screen.findByText('Previsão por categoria')).toBeTruthy(); expect(screen.queryByText(/Faturas de outubro/)).toBeNull()
    expect(text(card('Orçamento mensal'))).toContain('R$ 7.500,00 / R$ 12.500,00') // o resumo nunca some
  })

  it('lista as categorias com total previsto, legenda e componentes não alocados; o card independente de categorias não existe', async () => {
    mockApi(); fireEvent.click(await ready())
    const panel = await waitFor(() => document.getElementById('ov-card-details-total') as HTMLElement)
    await waitFor(() => expect(text(panel)).toContain('Moradia'))
    expect(text(panel)).toContain('Efetivado'); expect(text(panel)).toContain('Comprometido'); expect(text(panel)).toContain('Estimado')
    expect(within(panel).getAllByRole('button', { expanded: false }).filter(button => button.classList.contains('ov-catfc__row')).map(button => text(button))).toEqual(['▾MoradiaR$ 3.500,00', '▾AlimentaçãoR$ 2.200,00', '▾TransporteR$ 800,00'])
    expect(text(panel)).toContain('Estimativas não alocadas a categoriasR$ 1.000,00'); expect(text(panel)).toContain('Total previsto PFR$ 7.500,00')
    expect(text(panel)).not.toContain('Conciliação parcial'); expect(screen.queryByRole('region', { name: 'Despesas por categoria' })).toBeNull()
    expect(calls.filter(url => url.includes('/budget-categories?competence=2026-10'))).toHaveLength(1)
  })

  it('cada categoria expande a composição (efetivado, comprometido, estimado, subcategorias e perspectivas) e recolhe', async () => {
    mockApi(); fireEvent.click(await ready())
    const row = await screen.findByRole('button', { name: /Moradia/ })
    fireEvent.click(row)
    const detail = document.getElementById(row.getAttribute('aria-controls') as string) as HTMLElement
    expect(text(detail)).toContain('EfetivadoR$ 3.000,00'); expect(text(detail)).toContain('ComprometidoR$ 500,00'); expect(text(detail)).toContain('EstimadoR$ 0,00')
    expect(text(within(detail).getByRole('list', { name: 'Subcategorias de Moradia' }))).toBe('AluguelR$ 3.000,00MoradiaR$ 500,00')
    expect(text(within(detail).getByRole('list', { name: 'Composição de Moradia' }))).toBe('Fora dos cartõesR$ 3.500,00Despesas variáveisR$ 3.500,00')
    fireEvent.click(row); expect(document.getElementById(row.getAttribute('aria-controls') as string)).toBeNull()
  })

  it('"Ver todas as categorias" expande a lista completa no próprio painel, sem modal', async () => {
    mockApi(); fireEvent.click(await ready())
    const all = await screen.findByRole('button', { name: 'Ver todas as categorias' })
    expect(screen.queryByText('Lazer')).toBeNull(); fireEvent.click(all)
    expect(await screen.findByText('Lazer')).toBeTruthy(); expect(screen.queryByRole('dialog')).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Mostrar menos' })); expect(screen.queryByText('Lazer')).toBeNull()
  })

  it('o que as categorias não discriminam fica explícito e a conciliação é parcial; falha de carga permite nova tentativa', async () => {
    mockApi({ budgetCategories: budgetCategories({ state: 'Partial', unallocatedRealized: '300.00', unallocatedCommitted: '-50.00', reasons: ['RealizedNotDiscriminated', 'CommittedNotDiscriminated'] }) })
    fireEvent.click(await ready())
    const panel = await waitFor(() => document.getElementById('ov-card-details-total') as HTMLElement)
    await waitFor(() => expect(text(panel)).toContain('Efetivado não discriminado por categoriaR$ 300,00'))
    expect(text(panel)).toContain('Comprometido não discriminado por categoria-R$ 50,00'); expect(text(panel)).toContain('Conciliação parcial')
    cleanup(); mockApi({ budgetCategories: new Response('{}', { status: 500 }) })
    fireEvent.click(await ready()); expect(await screen.findByRole('button', { name: 'Recarregar' })).toBeTruthy()
  })

  it('conta isolada (meta global) não oferece o detalhamento por categoria', async () => {
    const base = budgetControl()
    mockApi({ overview: control({ scopeKind: 'account', targetsAttributable: false, total: { ...base.total, targetDefined: false, target: null, status: 'NoTarget' as const } }) }); renderPage()
    await waitFor(() => expect(text(card('Orçamento mensal'))).toContain('Meta total'))
    expect(within(card('Orçamento mensal')).queryByRole('button', { name: /ver despesas por categoria/ })).toBeNull()
  })
})

describe('Visão Geral — detalhamento dos cartões no orçamento', () => {
  const toggle = () => within(card('Orçamento mensal')).getByRole('button', { name: /Cartões de crédito/ })
  const open = async () => { renderPage(); const button = await waitFor(() => toggle()); fireEvent.click(button); return button }

  it('começa recolhido, sem consulta, com a linha igual; expande e recolhe pelo botão com aria-expanded', async () => {
    mockApi(); renderPage()
    const button = await waitFor(() => toggle())
    expect(button.getAttribute('aria-expanded')).toBe('false'); expect(calls.some(url => url.includes('/budget-cards'))).toBe(false)
    expect(text(within(card('Orçamento mensal')).getByRole('listitem', { name: 'Cartões de crédito' }))).toContain('70,0%')
    fireEvent.click(button)
    expect(button.getAttribute('aria-expanded')).toBe('true'); expect(button.getAttribute('aria-controls')).toBe('ov-card-details-cards')
    expect(await screen.findByText('Nubank')).toBeTruthy(); expect(calls.filter(url => url.includes('/budget-cards?competence=2026-10'))).toHaveLength(1)
    fireEvent.click(button)
    expect(screen.queryByText('Nubank')).toBeNull(); expect(text(card('Orçamento mensal'))).toContain('70,0%') // só o detalhamento some; os indicadores ficam
  })

  it('cada cartão mostra valor, estado da fatura, pagamento, datas e qualidade, sem barra individual, e leva a Cartões', async () => {
    mockApi({ budgetCards: budgetCards({ cards: [
      cardItem({ cardId: 'a', name: 'Itaú', projected: '4000.00', invoiceState: 'Closed', quality: 'Confirmed', paymentState: 'Partial' }),
      cardItem({ cardId: 'b', name: 'Nubank', invoiceState: 'ClosingUnconfirmed', paymentState: 'Unpaid', datesEstimated: true }),
      cardItem({ cardId: 'c', name: 'Inter', projected: '200.00', invoiceState: 'Future', closing: null, due: null, quality: 'Incomplete', paymentState: null }),
    ] }) })
    await open()
    const rows = await within(card('Orçamento mensal')).findAllByRole('button', { name: /Ver em Cartões/ })
    expect(rows.map(row => text(row))).toEqual([
      'ItaúFechada · paga em parte · Fecha 25/10 · Vence 02/11Confirmada pelo bancoR$ 4.000,00',
      'NubankFechamento não confirmado · não paga · Fecha 25/10 · Vence 02/11Datas estimadasR$ 3.000,00',
      'InterFutura · Datas ainda não conhecidas⚠ Dados parciaisR$ 200,00',
    ])
    expect(within(card('Orçamento mensal')).getAllByRole('progressbar')).toHaveLength(3) // só as três barras do orçamento
    fireEvent.click(rows[0]); expect(navigations.at(-1)).toEqual({ section: 'cards', context: undefined })
  })

  it('previsão alimentar adicional dentro da meta em linha separada e detalhamento parcial preservando o total oficial; cartão sem pagador é dito', async () => {
    mockApi({ budgetCards: budgetCards({ state: 'Partial', official: '3600.00', reasons: ['UnexplainedDifference', 'MissingPayerAccount'] }) })
    await open()
    expect(await screen.findByText('Previsão alimentar adicional dentro da meta')).toBeTruthy()
    const panel = document.getElementById('ov-card-details-cards') as HTMLElement
    expect(text(panel)).toContain('R$ 500,00'); expect(text(panel)).toContain('o total oficial dos cartões é R$ 3.600,00'); expect(text(panel)).toContain('cartão sem conta pagadora')
  })

  it('sem complemento aplicado, a reserva aparece como informação secundária e não entra na soma', async () => {
    mockApi({ budgetCards: budgetCards({ foodApplied: '0.00', foodReserve: '2000.00', allocated: '3000.00', total: '3000.00' }) })
    await open()
    const panel = await waitFor(() => document.getElementById('ov-card-details-cards') as HTMLElement)
    await waitFor(() => expect(text(panel)).toContain('Reserva alimentarR$ 2.000,00 dentro da meta dos cartões.'))
    expect(text(panel)).not.toContain('Previsão alimentar adicional')
  })

  it('competência sem cartões e falha de carregamento com nova tentativa', async () => {
    mockApi({ budgetCards: budgetCards({ cards: [], foodApplied: '0.00', foodReserve: null, allocated: '0.00', total: '0.00' }) })
    await open(); expect(await screen.findByText('Nenhum cartão com gasto nesta competência.')).toBeTruthy()
    cleanup(); mockApi({ budgetCards: new Response('{}', { status: 500 }) })
    await open(); expect(await screen.findByRole('button', { name: 'Recarregar' })).toBeTruthy()
  })
})

describe('Visão Geral — detalhamento das despesas fora dos cartões no orçamento', () => {
  const toggle = () => within(card('Orçamento mensal')).getByRole('button', { name: /Despesas fora dos cartões/ })
  const cards = () => within(card('Orçamento mensal')).getByRole('button', { name: /Cartões de crédito/ })

  it('começa recolhido e sem consulta; abre a lista com estado, data, categoria e valor de cada despesa, e recolhe; é exclusivo com o dos cartões', async () => {
    mockApi(); renderPage()
    const button = await waitFor(() => toggle())
    expect(button.getAttribute('aria-expanded')).toBe('false'); expect(calls.some(url => url.includes('/budget-outside'))).toBe(false)
    fireEvent.click(button)
    expect(button.getAttribute('aria-expanded')).toBe('true'); expect(button.getAttribute('aria-controls')).toBe('ov-card-details-outside')
    const list = await screen.findByRole('list', { name: 'Despesas fora dos cartões de outubro' })
    expect([...list.querySelectorAll('li')].map(li => text(li))).toEqual([
      'AluguelPaga · 05/10 · ServiçosR$ 2.500,00', 'Parcela do carroPrevista · 24/10 · FinanciamentoR$ 1.180,00', 'Boleto ZaffariAgendada no banco · 15/10R$ 320,00'])
    const panel = document.getElementById('ov-card-details-outside') as HTMLElement
    expect(text(panel)).toContain('PagasR$ 2.500,00'); expect(text(panel)).toContain('A pagarR$ 1.500,00'); expect(text(panel)).toContain('3 despesas')
    expect(calls.filter(url => url.includes('/budget-outside?competence=2026-10'))).toHaveLength(1)
    fireEvent.click(cards()); expect(await screen.findByText(/Faturas de outubro/)).toBeTruthy()
    expect(button.getAttribute('aria-expanded')).toBe('false'); expect(document.getElementById('ov-card-details-outside')).toBeNull()
    fireEvent.click(button); await screen.findByRole('list', { name: 'Despesas fora dos cartões de outubro' }); fireEvent.click(button)
    expect(document.getElementById('ov-card-details-outside')).toBeNull(); expect(text(card('Orçamento mensal'))).toContain('R$ 7.500,00 / R$ 12.500,00') // o resumo nunca some
  })

  it('detalhamento parcial preserva o total oficial; competência sem despesas e falha com nova tentativa', async () => {
    mockApi({ budgetOutside: budgetOutside({ state: 'Partial', official: '4100.00', reasons: ['UnexplainedDifference'] }) }); renderPage()
    fireEvent.click(await waitFor(() => toggle()))
    await waitFor(() => expect(text(document.getElementById('ov-card-details-outside') as HTMLElement)).toContain('o total oficial das despesas fora dos cartões é R$ 4.100,00'))
    cleanup(); mockApi({ budgetOutside: budgetOutside({ items: [], realized: '0.00', committed: '0.00', total: '0.00', official: '0.00' }) }); renderPage()
    fireEvent.click(await waitFor(() => toggle())); expect(await screen.findByText('Nenhuma despesa fora dos cartões nesta competência.')).toBeTruthy()
    cleanup(); mockApi({ budgetOutside: new Response('{}', { status: 500 }) }); renderPage()
    fireEvent.click(await waitFor(() => toggle())); expect(await screen.findByRole('button', { name: 'Recarregar' })).toBeTruthy()
  })
})

describe('Visão Geral — ocultar valores', () => {
  afterEach(() => act(() => setValuesHidden(false)))
  it('com a página já aberta, nenhum valor em reais sobra em texto, rótulo ou dica', async () => {
    mockApi(); const { container } = renderPage(); await loaded()
    await screen.findByRole('region', { name: 'Próximas ações' })
    const amounts = () => [...container.querySelectorAll('*')].flatMap(element => [...[...element.childNodes].filter(node => node.nodeType === Node.TEXT_NODE).map(node => node.textContent), ...['aria-label', 'aria-valuetext', 'title'].map(name => element.getAttribute(name))])
      .map(plain).filter(value => /R\$ ?\d|\d,\d{2}(?!\d|%)/.test(value))
    expect(amounts().length).toBeGreaterThan(20)
    act(() => setValuesHidden(true))
    expect(amounts()).toEqual([])
    expect(text(card('Próximas ações'))).toContain('R$ •••• em aberto.')
  })
})

describe('Visão Geral — pontos de atenção', () => {
  it('risco de caixa ou da meta fica visível e objetivo; secundários levam à tela onde se resolvem', async () => {
    mockApi(); renderPage()
    const alerts = await screen.findByRole('region', { name: 'Próximas ações' })
    await within(alerts).findByText('Há compromissos vencidos e não pagos.') // a região aparece antes de os itens carregarem
    const items = () => [...(alerts.querySelector('.ov-actions')?.children ?? [])]
    expect(text(items()[0])).toContain('Há compromissos vencidos e não pagos.'); expect(text(items()[0])).toContain('R$ 100,00 em aberto.'); expect(text(items()[0])).toContain('Prioridade alta')
    expect(text(items()[1])).toContain('A recuperação projetada está abaixo da meta.')
    expect(items()).toHaveLength(2) // os demais ficam no sino, na mesma ordem
    const bell = await openBell(alerts)
    expect(within(bell).getAllByRole('listitem').filter(li => li.classList.contains('ov-alert'))).toHaveLength(6)
    expect(within(bell).getByText('Evidências e alternativas')).toBeTruthy()
    fireEvent.click(within(bell).getByRole('button', { name: 'Revisar classificação ›' }))
    expect(screen.queryByRole('dialog', { name: 'Todos os avisos' })).toBeNull() // escolher uma ação fecha o sino
    expect(navigations.at(-1)).toMatchObject({ section: 'automation', context: { review: { kind: 'category' } } })
  })

  it('"Ver vencimentos" abre a Agenda na competência selecionada', async () => {
    mockApi(); renderPage('2026-10')
    const alerts = await screen.findByRole('region', { name: 'Próximas ações' })
    fireEvent.click(within(alerts).getByRole('button', { name: /Ver vencimentos$/ }))
    expect(navigations.at(-1)).toEqual({ section: 'calendar', context: { month: '2026-10' } })
  })

  it('pendências da fila viram um único atalho "Requer sua decisão", que substitui os avisos separados de revisão e classificação', async () => {
    mockApi({ review: { ...emptyReview, items: [{ postingId: 'a', accounted: false, description: 'PIX', reason: null, linkDisplayName: 'Conta', allowedResolutions: [] }], total: 1 }, classification: { ...emptyClassification, items: [{ action: 'Transaction', recordId: 'k', description: 'Loja', amount: '10.00', date: '2026-10-02' }], total: 2 } })
    renderPage()
    const alerts = await screen.findByRole('region', { name: 'Próximas ações' })
    const bell = await openBell(alerts)
    const shortcut = (await within(bell).findByText('3 pendências requerem sua decisão.')).closest('li') as HTMLElement
    expect(text(shortcut)).toContain('Atenção')
    expect(text(shortcut)).toContain('1 fora dos totais até a revisão.')
    expect(within(bell).getAllByRole('listitem').filter(item => /sua decisão/.test(text(item)))).toHaveLength(1)
    expect(within(bell).queryByRole('button', { name: 'Revisar classificação ›' })).toBeNull()
    fireEvent.click(within(shortcut).getByRole('button', { name: 'Ver o que requer sua decisão ›' }))
    expect(navigations.at(-1)).toEqual({ section: 'automation', context: { automationTab: 'decisions' } })
  })

  it('se a fila falha, a lista avisa que pode estar incompleta e mantém os avisos antigos por fonte', async () => {
    mockApi({ review: new Response('{}', { status: 500 }), classification: new Response('{}', { status: 500 }) }); renderPage()
    const alerts = await screen.findByRole('region', { name: 'Próximas ações' })
    expect(await within(alerts).findByRole('alert')).toBeTruthy()
    expect(within(await openBell(alerts)).getByRole('button', { name: 'Revisar classificação ›' })).toBeTruthy()
  })

  it('sem pontos de atenção, mostra uma mensagem compacta (e nunca uma lista vazia)', async () => {
    const base = decision()
    mockApi({ overview: withSummary({ classification: { state: 'Complete', needsReview: 0, notEvaluated: 0 }, decision: { ...base, commitments: { ...base.commitments, overdue: '0.00' }, recovery: { ...base.recovery, gapToTarget: '100.00' } }, budgetControl: budgetControl({ pressures: [], recommendations: [] }), pfBudgetControl: budgetControl({ scopeKind: 'pf', pressures: [], recommendations: [] }) }) }); renderPage()
    await loaded()
    const actions = await screen.findByRole('region', { name: 'Próximas ações' })
    await waitFor(() => expect(text(actions)).toContain('Nenhuma ação prioritária identificada com os dados atuais.'))
    expect(within(actions).queryAllByRole('listitem')).toHaveLength(0)
  })

  it('falha de uma fonte avisa que a lista pode estar incompleta e oferece "Tentar novamente"', async () => {
    mockApi({ overview: new Response('{}', { status: 500 }) }); renderPage()
    const actions = await screen.findByRole('region', { name: 'Próximas ações' })
    expect(await within(actions).findByRole('alert')).toBeTruthy()
    expect(text(actions)).toContain('pode estar incompleta')
    expect(within(actions).getByRole('button', { name: 'Tentar novamente' })).toBeTruthy()
    expect(text(actions)).not.toContain('Nenhuma ação prioritária')
  })
})

describe('Visão Geral — ações prioritárias ao trocar o recorte', () => {
  it('trocar a competência rapidamente nunca exibe ações do recorte anterior, nem quando a resposta antiga chega depois', async () => {
    const pending: ((response: Response) => void)[] = []
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/financial-dashboard/overview')) {
        if (url.includes('competence=2026-10')) return Promise.resolve(answer(overview))
        return new Promise<Response>(resolve => pending.push(resolve))
      }
      if (url.includes('/financial-dashboard/plan-actual')) return Promise.resolve(answer(planActual))
      if (url.includes('/monthly-plan/six-months')) return Promise.resolve(answer(sixMonths))
      return Promise.resolve(new Response('{}', { status: 404 }))
    }))
    renderPage(); await loaded()
    const actions = () => screen.getByRole('region', { name: 'Próximas ações' })
    await waitFor(() => expect(text(actions())).toContain('Há compromissos vencidos e não pagos.'))
    const base = decision()
    const calm = withSummary({ decision: { ...base, commitments: { ...base.commitments, overdue: '0.00' }, recovery: { ...base.recovery, gapToTarget: '100.00' } }, budgetControl: budgetControl({ pressures: [], recommendations: [] }), pfBudgetControl: budgetControl({ scopeKind: 'pf', pressures: [], recommendations: [] }) })

    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    await waitFor(() => expect(pending).toHaveLength(1))
    expect(text(actions())).not.toContain('Há compromissos vencidos') // a ação do mês anterior sai assim que o recorte muda
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    await waitFor(() => expect(pending).toHaveLength(2))
    pending[1](answer(calm)) // a resposta mais recente chega primeiro
    await waitFor(() => expect(text(actions())).not.toContain('Verificando pontos de atenção'))
    pending[0](answer(overview)) // a resposta antiga, com a ação, chega por último
    await new Promise(resolve => setTimeout(resolve, 30))
    expect(text(actions())).not.toContain('Há compromissos vencidos')
  })
})

describe('Visão Geral — alertas do orçamento PF', () => {
  it('o alerta de cartões acima da meta é o do orçamento PF e não muda ao trocar a conta (PF, PJ ou consolidado)', async () => {
    const pf = budgetControl({ scopeKind: 'pf' }); const bank = budgetControl({ scopeKind: 'account', pressures: [], recommendations: [] })
    mockApi({ overview: withSummary({ budgetControl: bank, pfBudgetControl: pf }) }); renderPage()
    const alerts = await screen.findByRole('region', { name: 'Próximas ações' })
    await openBell(alerts)
    const cards = () => within(screen.getByRole('dialog', { name: 'Todos os avisos' })).getAllByText(/Cartões acima da meta mensal/)
    expect(cards()).toHaveLength(1)
    expect(text(cards()[0].closest('li'))).toContain('Excesso de R$ 400,00 sobre a meta.')
    await waitFor(() => expect(screen.getByLabelText('Conta ou consolidado').querySelector('option[value="account:pj"]')).not.toBeNull())
    for (const choice of ['account:pj', 'all']) {
      fireEvent.change(screen.getByLabelText('Conta ou consolidado'), { target: { value: choice } })
      await waitFor(() => expect(calls.some(url => url.includes(choice === 'all' ? 'scope=all' : 'accountId=pj'))).toBe(true))
      await waitFor(() => expect(text(cards()[0].closest('li'))).toContain('Excesso de R$ 400,00'))
    }
  })
})

describe('Visão Geral — faixa de indicadores', () => {
  const outlook = (over: Partial<OverdraftOutlook> = {}): OverdraftOutlook => ({ accountId: 'pf', horizonMonths: 12, known: { exitMonth: '2026-12', deepestMonth: '2026-11', deepestUsed: '1500.00' },
    targets: null, targetsState: 'NotDefined', monthsWithoutTargets: [], charges: null, chargesIncluded: false, ...over })

  it('mês corrente numa conta: menor saldo com o dia, resultado com o saldo inicial e a recuperação do cheque especial sem juros', async () => {
    mockApi({ plan: plan({ situation: { ...planActual.situation, projectedOpening: '-1300.00' } }),
      outlook: outlook() }); renderPage()
    const situation = await findCard('Situação do mês')
    await waitFor(() => expect(text(situation)).toContain('Menor saldo previstoR$ 400,00em 20/11/2026'))
    const result = screen.getByRole('article', { name: 'Resultado de caixa projetado' })
    // Um resultado positivo convive com saldo negativo: a legenda diz o período e de onde o mês partiu.
    await waitFor(() => expect(text(result)).toContain('01 a 31/10/2026 · saldo inicial de -R$ 1.300,00'))
    expect(text(result)).toContain('+R$ 950,00'); expect(result.querySelector('[data-tone="income"]')).toBeTruthy()
    const exit = await findCard('Recuperação financeira')
    await waitFor(() => expect(text(exit)).toContain('Dezembro de 2026'))
    expect(text(exit)).toContain('R$ 1.500,00 · nov/26'); expect(text(exit)).not.toContain('-R$'); expect(text(exit)).toContain('Sem juros e IOF')
    expect(text(exit)).toContain('Saída prevista do cheque especial, considerando só o já conhecido')
    expect(calls).toContain('/api/financial-workspaces/w/monthly-plan/overdraft-outlook?accountId=pf')
    fireEvent.click(within(exit).getByRole('button', { name: /Ver recuperação/ }))
    expect(navigations.at(-1)).toEqual({ section: 'planning', context: { planningTab: 'projection', competence: '2026-10', recoveryScope: { kind: 'account', accountId: 'pf' } } })
  })

  const range = () => outlook({ known: { exitMonth: '2027-05', deepestMonth: '2026-11', deepestUsed: '1500.00' }, targets: { exitMonth: '2027-08', deepestMonth: '2027-01', deepestUsed: '2300.00' },
    targetsState: 'Applied', charges: '310.00', chargesIncluded: true })

  it('FINUX-43: com metas, a saída é uma faixa e as premissas abrem em um toque', async () => {
    mockApi({ outlook: range() }); renderPage()
    const exit = await findCard('Recuperação financeira')
    await waitFor(() => expect(text(exit)).toContain('Entre maio e agosto de 2027Saída prevista do cheque especial, conforme seus gastos'))
    expect(text(exit)).toContain('R$ 1.500,00 · nov/26Até R$ 2.300,00 gastando até as metas'); expect(text(exit)).toContain('Juros e IOF estimados até mai/27R$ 310,00')
    const premises = within(exit).getByText('Como estimamos a saída').closest('details')!
    expect(premises.open).toBe(false); expect(within(premises).getAllByRole('listitem', { hidden: true }).map(text)).toEqual([
      'Só com o já conhecido: saída em maio de 2027; maior uso de R$ 1.500,00 em nov/26.', 'Gastando até as metas do orçamento: saída em agosto de 2027; maior uso de R$ 2.300,00 em jan/27.',
      'A saída é o primeiro mês sem usar o limite em nenhum dia, sem voltar a usá-lo depois.', 'Os gastos até as metas são distribuídos pelos dias do mês; os dos cartões pesam no vencimento da fatura.',
      'Os juros e o IOF desses gastos estão incluídos e contam dentro da meta, como no orçamento.'])
  })

  it('FINUX-43: no celular, o bloco "Hoje" traz os dois cenários da saída, com as premissas no próprio bloco', async () => {
    vi.stubGlobal('matchMedia', (query: string) => ({ matches: true, media: query, addEventListener: () => {}, removeEventListener: () => {} }))
    const base = decision()
    mockApi({ overview: { ...baseOverview, decision: { ...base, recovery: { ...base.recovery, expectedClosingUsed: '1500.00' } } }, outlook: range() }); renderPage()
    // A saída só é consultada depois do mês e da conta: cada etapa tem a sua espera.
    await screen.findByRole('region', { name: 'Hoje' })
    await waitFor(() => expect(calls.some(url => url.includes('overdraft-outlook'))).toBe(true))
    await waitFor(() => expect(text(card('Hoje'))).toContain('Saída do cheque especialProjeção atualSó com o já conhecidoMaio de 2027Se gastar até as metasAgosto de 2027'))
    expect(within(card('Hoje')).getByText('Como calculamos')).toBeTruthy()
    // Sem saída gastando até as metas: o segundo cenário diz isso, em vez de só a data otimista.
    cleanup(); mockApi({ overview: { ...baseOverview, decision: { ...base, recovery: { ...base.recovery, expectedClosingUsed: '1500.00' } } }, outlook: { ...range(), targets: { exitMonth: null, deepestMonth: '2027-03', deepestUsed: '2600.00' } } }); renderPage()
    await waitFor(() => expect(text(card('Hoje'))).toContain('Maio de 2027Se gastar até as metasSem saída em 12 meses'))
  })

  it('com a taxa cadastrada não há ressalva de juros; sem saída no horizonte isso é dito', async () => {
    mockApi({ outlook: outlook({ known: { exitMonth: null, deepestMonth: '2026-10', deepestUsed: '900.00' }, charges: '72.00', chargesIncluded: true }) }); renderPage()
    const exit = await findCard('Recuperação financeira')
    await waitFor(() => expect(text(exit)).toContain('Sem saída prevista'))
    expect(text(exit)).toContain('nos próximos 12 meses'); expect(text(exit)).not.toContain('Sem juros e IOF'); expect(text(exit)).toContain('Juros e IOF estimados em 12 mesesR$ 72,00')
  })

  it('com a recuperação na página, o cheque especial em uso da mesma conta fica só no sino', async () => {
    mockApi({ plan: overdraftPlan({ accounts: [{ ...accountOverdraft, accountId: 'pf' }] }), outlook: outlook({ known: { exitMonth: '2026-11', deepestMonth: '2026-10', deepestUsed: '900.00' } }) }); renderPage()
    await waitFor(() => expect(text(card('Recuperação financeira'))).toContain('Novembro de 2026'))
    const actions = card('Próximas ações')
    expect(text(actions)).not.toContain('Cheque especial em uso')
    expect(text(await openBell(actions))).toContain('Cheque especial em uso')
  })

  it('conta que não fica negativa no horizonte (ou projeção indisponível) não ganha o indicador', async () => {
    mockApi({ outlook: outlook({ known: null }) }); renderPage()
    await loaded()
    await waitFor(() => expect(calls.some(url => url.includes('overdraft-outlook'))).toBe(true))
    await waitFor(() => expect(screen.queryByRole('region', { name: 'Recuperação financeira' })).toBeNull())
  })
})

describe('Visão Geral — evolução diária do saldo', () => {
  const day = (date: string, closingBalance: string | null, chartPosition: number | null) => ({ date, kind: 'Realized' as const, income: '0.00', expense: '0.00', transferIn: '0.00', transferOut: '0.00', closingBalance,
    hasOverduePending: false, isNegative: closingBalance?.startsWith('-') ?? false, chartPosition, unavailableReason: null })
  const risk = { minimumProjectedBalance: null, firstNegativeProjectedDate: null, endingProjectedBalance: null }

  it('FINUX-54: quando o ponto de hoje difere do saldo do banco, uma linha diz por quê; com o mesmo valor, nada é dito', async () => {
    const today = todayInSaoPaulo()
    const series = (closing: string) => ({ from: today, through: today, accountId: 'pf', openingBalance: '0.00', unavailableReason: null, risk, days: [day(today, closing, 500)] })
    mockApi({ balances: series('-1450.00') }); renderPage(today.slice(0, 7))
    await waitFor(() => expect(text(card('Evolução do saldo'))).toContain('já considera o que está vencido e o que vence hoje'))
    cleanup()
    mockApi({ balances: series('-1000.00') }); renderPage(today.slice(0, 7))
    await within(await findCard('Evolução do saldo')).findByRole('img')
    expect(text(card('Evolução do saldo'))).not.toContain('já considera')
  })

  it('usa a série diária da Agenda para a conta e o mês do recorte, com resumo em texto e tabela com todos os dias', async () => {
    mockApi({ balances: { from: '2026-10-01', through: '2026-10-31', accountId: 'pf', openingBalance: '0.00', unavailableReason: null, risk, days: [day('2026-10-01', '-500.00', 1000), day('2026-10-02', '-200.00', 400), day('2026-10-03', '0.10', 0)] } }); renderPage()
    const trend = await findCard('Evolução do saldo')
    const chart = await within(trend).findByRole('img', { name: /Saldo diário de Outubro de 2026/ })
    expect(plain(chart.getAttribute('aria-label'))).toContain('01/10/2026: -R$ 500,00'); expect(plain(chart.getAttribute('aria-label'))).toContain('03/10/2026: R$ 0,10')
    expect(within(within(trend).getByRole('region', { name: 'Saldo por dia' })).getAllByRole('row')).toHaveLength(4)
    expect(text(within(trend).getByRole('list', { name: 'Legenda' }))).toBe('RealizadoAbaixo de zero')
    expect(calls.filter(url => url.includes('/financial-calendar/balances'))).toEqual(['/api/financial-workspaces/w/financial-calendar/balances?from=2026-10-01&through=2026-10-31&accountId=pf'])
  })

  it('sem saldo inicial diz o motivo, sem gráfico; falha recarrega só o gráfico e não derruba os indicadores', async () => {
    mockApi({ balances: { from: '2026-10-01', through: '2026-10-31', accountId: 'pf', openingBalance: null, unavailableReason: 'OpeningBalanceNotConfigured', risk, days: [] } }); renderPage()
    await waitFor(() => expect(text(card('Evolução do saldo'))).toContain('Sem saldo inicial configurado'))
    expect(within(card('Evolução do saldo')).queryByRole('img')).toBeNull()
    cleanup()
    mockApi(); renderPage()
    const retry = await within(await findCard('Evolução do saldo')).findByRole('button', { name: 'Recarregar a evolução do saldo' })
    expect(text(card('Resumo do mês'))).toContain('-R$ 1.000,00')
    const before = [...calls]; const isBalances = (url: string) => url.includes('/financial-calendar/balances')
    fireEvent.click(retry)
    await waitFor(() => expect(calls.slice(before.length).filter(isBalances)).toHaveLength(1))
    // Recarregar é chamar de novo: nenhuma outra consulta se repete. Uma carga inicial que chegue atrasada (máquina lenta) não é recarga.
    expect(calls.slice(before.length).filter(url => !isBalances(url) && before.includes(url))).toEqual([])
  })
})

describe('Visão Geral — contas, compromissos, metas e lançamentos', () => {
  it('contas com saldo de hoje; saldo indisponível dito como tal', async () => {
    mockApi(); renderPage()
    const accounts = await findCard('Contas')
    await waitFor(() => expect(text(accounts)).toContain('Conta A'))
    expect(text(accounts)).toContain('-R$ 150,25'); expect(text(accounts)).toContain('Sem saldo inicial configurado')
    fireEvent.click(within(accounts).getByRole('button', { name: 'Ver contas ›' }))
    expect(navigations.at(-1)?.section).toBe('accounts')
  })

  it('conta integrada: mostra o saldo do banco com o momento da observação e, quando difere, o calculado rotulado', async () => {
    const items = overview.accounts.items.map(a => a.accountId === 'pf' ? { ...a, bankBalance: '2851.51', bankObservedAt: '2026-10-20T23:05:00Z' } : a)
    mockApi({ overview: { ...overview, accounts: { ...overview.accounts, items } } }); renderPage()
    const accounts = await findCard('Contas')
    await waitFor(() => expect(text(accounts)).toContain('R$ 2.851,51'))
    // O mesmo número do "Saldo bancário observado"; o calculado (3.000,00) não aparece solto, sem rótulo, ao lado dele.
    expect(text(accounts)).toContain('no banco · 20/10/2026 às 20:05'); expect(text(accounts)).toContain('calculado R$ 3.000,00')
    expect(text(accounts)).toContain('calculado pelos lançamentos') // conta sem integração: o saldo exibido é o calculado, e diz isso
  })

  it('compromissos: vencidos primeiro, cada um leva à Agenda no mês do vencimento, com os totais do servidor', async () => {
    mockApi(); renderPage()
    const upcoming = await findCard('Próximos compromissos')
    const rows = await within(upcoming).findAllByRole('button', { name: /R\$/ })
    expect(plain(rows[0].getAttribute('aria-label'))).toMatch(/^Internet, 10\/10\/2026, R\$ 120,40, vencido$/)
    fireEvent.click(within(upcoming).getByRole('button', { name: /Financiamento - parcela 4/ }))
    expect(navigations.at(-1)).toEqual({ section: 'calendar', context: { month: '2026-11' } })
    expect(text(upcoming)).toContain('Agenda até 15/11/2026 (7)R$ 900,07'); expect(text(upcoming)).toContain('1 vencido(s) · R$ 120,40')
  })

  it('metas ativas aparecem compactas; sem metas ativas o bloco não ocupa espaço', async () => {
    mockApi(); renderPage()
    const goals = await findCard('Objetivos')
    expect(text(goals)).toContain('Reserva de emergência'); expect(text(goals)).toContain('25,0%')
    fireEvent.click(within(goals).getByRole('button', { name: 'Reserva de emergência' }))
    expect(navigations.at(-1)).toEqual({ section: 'goals', context: { goalId: 'g1' } })
    cleanup()
    mockApi({ overview: withSummary({ goals: { ...overview.goals, items: [], activeCount: 0 } }) }); renderPage()
    await loaded()
    expect(screen.queryByRole('region', { name: 'Objetivos' })).toBeNull()
  })

  it('quem aguarda classificação é classificado na própria linha: grava só a categoria e recarrega a Visão Geral', async () => {
    mockApi(); renderPage()
    const recent = await findCard('Últimos lançamentos')
    const select = await within(recent).findByRole('combobox', { name: 'Categoria de Salário' })
    await waitFor(() => expect(categoryOptionsOf(select)).toEqual(['Salário'])) // só categorias de receita
    const before = calls.filter(url => url.includes('/financial-dashboard/overview')).length
    chooseCategory(select, 'Salário')
    await waitFor(() => expect(calls).toContain('PUT /api/financial-workspaces/w/transactions/r2/category'))
    await waitFor(() => expect(calls.filter(url => url.includes('/financial-dashboard/overview')).length).toBeGreaterThan(before))
    expect(within(recent).queryByRole('combobox', { name: 'Categoria de Mercado' })).toBeNull() // já classificado: sem seletor
  })

  it('classificação recusada pelo servidor mostra o motivo e não recarrega', async () => {
    mockApi({ classify: new Response(JSON.stringify({ errors: { categoryId: ['Categoria inativa.'] } }), { status: 400, headers: { 'Content-Type': 'application/problem+json' } }) }); renderPage()
    const select = await within(await findCard('Últimos lançamentos')).findByRole('combobox', { name: 'Categoria de Salário' })
    await waitFor(() => expect((select as HTMLInputElement).disabled).toBe(false))
    chooseCategory(select, 'Salário')
    expect((await screen.findByText('Categoria inativa.')).getAttribute('role')).toBe('alert')
  })

  it('últimos lançamentos em tabela, com receita e despesa ditas em texto, e "Ver todos" no período e conta', async () => {
    mockApi(); renderPage()
    const recent = await findCard('Últimos lançamentos')
    const rows = await within(recent).findAllByRole('row')
    expect(text(rows[1])).toContain('Mercado'); expect(text(rows[1])).toContain('Despesa − R$ 45,90')
    expect(text(rows[2])).toContain('Receita + R$ 2.000,00'); expect(text(rows[2])).toContain('Aguardando classificação')
    fireEvent.click(within(recent).getByRole('button', { name: 'Ver todos ›' }))
    expect(navigations.at(-1)).toMatchObject({ section: 'transactions', context: { transactions: { from: '2026-10-01', to: '2026-10-16', accountId: 'pf' } } })
  })
})

describe('Visão Geral — filtros', () => {
  it('as setas e o campo trocam a competência; o seletor troca a conta; tudo recarrega no mesmo recorte', async () => {
    mockApi(); renderPage()
    await loaded()
    fireEvent.click(screen.getByRole('button', { name: 'Mês anterior' }))
    await waitFor(() => expect(calls.filter(url => url.includes('competence=2026-09')).length).toBe(3)) // overview, evolução e o que mudou
    expect((screen.getByLabelText('Competência') as HTMLInputElement).value).toBe('2026-09')
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    await waitFor(() => expect(calls.some(url => url.includes('competence=2026-11'))).toBe(true))
    fireEvent.change(screen.getByLabelText('Conta ou consolidado'), { target: { value: 'account:pj' } })
    await waitFor(() => expect(calls.filter(url => url.includes('scope=account') && url.includes('accountId=pj')).length).toBe(4)) // plan-actual, overview, o que mudou e UM planejamento de seis meses, compartilhado pela evolução e pelo guia de configuração
  })

  it('lista a conta principal, o consolidado e cada conta; novo lançamento reutiliza Lançamentos', async () => {
    mockApi(); renderPage()
    const select = await screen.findByLabelText('Conta ou consolidado')
    await waitFor(() => expect(within(select).getAllByRole('option').length).toBeGreaterThanOrEqual(4))
    const options = within(select).getAllByRole('option').map(option => option.textContent)
    expect(options[0]).toBe('Conta principal · Conta A'); expect(options[1]).toBe('Todas as contas (consolidado)'); expect(options).toContain('Conta B · PJ')
    fireEvent.click(screen.getByRole('button', { name: '+ Novo lançamento' }))
    expect(navigations.at(-1)).toEqual({ section: 'transactions', context: { newTransaction: true } })
  })
})

describe('Visão Geral — estados e falhas', () => {
  it('falha de plan-actual: o cheque especial diz que falhou e recarrega só ele; o saldo do banco e o resultado continuam válidos', async () => {
    mockApi({ plan: new Response('{}', { status: 500 }) }); renderPage()
    const retry = await screen.findByRole('button', { name: 'Recarregar o cheque especial' })
    expect(text(card('Saldo e cheque especial'))).toContain('-R$ 1.000,00')
    expect(text(card('Resultado do mês'))).toContain('R$ 950,00') // a falha do plan-actual não derruba o resultado
    const before = calls.length
    fireEvent.click(retry)
    await waitFor(() => expect(calls.length).toBe(before + 1))
    expect(calls.at(-1)).toContain('/financial-dashboard/plan-actual')
  })

  it('falha da visão geral: o saldo cai para o calculado, com esse nome, e a recarga é só dela', async () => {
    mockApi({ overview: new Response('{}', { status: 500 }) }); renderPage()
    const retry = await screen.findByRole('button', { name: 'Recarregar a Visão Geral' })
    await waitFor(() => expect(text(card('Saldo e cheque especial'))).toContain('Saldo calculado'))
    const before = calls.length
    fireEvent.click(retry)
    await waitFor(() => expect(calls.length).toBe(before + 1))
    expect(calls.at(-1)).toContain('/financial-dashboard/overview')
  })

  it('blocos indisponíveis dentro da resposta são ditos como indisponíveis, nunca vazios ou zero', async () => {
    mockApi({ overview: withSummary({ commitments: { ...overview.commitments, state: 'Unavailable' }, recent: { ...overview.recent, state: 'Unavailable', items: [], totalCount: 0 } }) }); renderPage()
    expect(await screen.findByText('Não foi possível carregar os compromissos da Agenda.')).toBeTruthy()
    expect(screen.getByText('Não foi possível carregar os lançamentos.')).toBeTruthy()
  })

  it('não apresenta dados fictícios: sem resposta da API, nenhum valor financeiro aparece', async () => {
    mockApi({ plan: new Response('{}', { status: 500 }), overview: new Response('{}', { status: 500 }), evolution: new Response('{}', { status: 500 }) }); renderPage()
    await waitFor(() => expect(screen.getAllByRole('alert').length).toBeGreaterThanOrEqual(3))
    expect(screen.queryByText(/R\$/)).toBeNull()
  })
})

describe('Visão Geral — saldo e cheque especial (T14.3)', () => {
  const limit = { contractedLimit: '5000.00', used: '1000.00', available: '4000.00', utilizationPercent: '20.0', exceedsLimit: false, projectedUsed: '400.00', projectedAvailable: '4600.00', projectedPercent: '8.0' }

  it('mostra limite contratado, utilizado, disponível, utilização, projeção do fechamento e diz que limite disponível não é saldo próprio', async () => {
    mockApi({ plan: overdraftPlan(), overview: withSummary({ monthlyResult: { ...monthlyResult, overdraft: limit } }) }); renderPage()
    const overdraft = await screen.findByLabelText('Cheque especial')
    await waitFor(() => expect(text(overdraft)).toContain('Limite disponível'))
    expect(text(overdraft)).toContain('R$ 1.000,00 de R$ 5.000,00'); expect(text(overdraft)).toMatch(/Limite disponívelR\$ 4\.000,00/); expect(text(overdraft)).toMatch(/Utilização20,0%/)
    expect(text(overdraft)).toMatch(/Utilizado no fechamentoR\$ 400,00 \(8,0%\)/); expect(text(overdraft)).toMatch(/Disponível no fechamentoR\$ 4\.600,00/)
    expect(text(overdraft)).toContain('Limite disponível é crédito do banco, não saldo próprio.')
    expect(text(card('Saldo e cheque especial'))).toContain('Saldo bancário observado'); expect(text(card('Saldo e cheque especial'))).toContain('Posição do banco em 04/11/2026')
  })

  it('juros e IOF estimados aparecem só quando a API os calculou', async () => {
    mockApi({ plan: overdraftPlan(), overview: withSummary({ monthlyResult: { ...monthlyResult, overdraft: { ...limit, estimatedCharges: '823.15' } } }) }); renderPage()
    await waitFor(() => expect(text(screen.getByLabelText('Cheque especial'))).toMatch(/Juros e IOF estimados no mêsR\$ 823,15/))
    // FINUX-37: depois do débito real a estimativa some, mas o custo do mês continua.
    cleanup()
    mockApi({ plan: overdraftPlan(), overview: { ...withDecision({ overdraftCost: overdraftCost({ total: '809.84', iof: '0.00', estimated: '0.00', nextDebitDate: null }) }), monthlyResult: { ...monthlyResult, overdraft: limit } } }); renderPage()
    await waitFor(() => expect(text(screen.getByLabelText('Cheque especial'))).toMatch(/Juros e IOF no mêsR\$ 809,84 \(já debitados\)/))
    cleanup()
    mockApi({ plan: overdraftPlan(), overview: withSummary({ monthlyResult: { ...monthlyResult, overdraft: limit } }) }); renderPage()
    await waitFor(() => expect(text(screen.getByLabelText('Cheque especial'))).toContain('Limite disponível'))
    expect(text(screen.getByLabelText('Cheque especial'))).not.toContain('Juros e IOF estimados')
  })

  it('avisa quando o limite utilizado e o saldo informados pelo banco não batem, com os dois valores; sem divergência não há aviso', async () => {
    const base = decision(), diverging = overdraftPlan({ usedLatest: '854.85', reasons: ['OverdraftNotDerivableFromBalance'] })
    mockApi({ plan: diverging, overview: withDecision({ context: { ...base.context, bankBalance: '-1729.83', overdraftUsed: '1729.83' } }) }); renderPage()
    await waitFor(() => expect(text(screen.getByLabelText('Cheque especial'))).toContain('Valores do banco não batem'))
    expect(text(screen.getByLabelText('Cheque especial'))).toContain('O banco informou R$ 854,85 de limite utilizado, mas o saldo da conta indica R$ 1.729,83.')
    cleanup()
    mockApi({ plan: overdraftPlan(), overview: withDecision({}) }); renderPage()
    await waitFor(() => expect(text(screen.getByLabelText('Cheque especial'))).toContain('R$ 1.000,00'))
    expect(text(screen.getByLabelText('Cheque especial'))).not.toContain('não batem')
  })

  it('meta cumprida só quando a projeção a cumpre; abaixo da meta é dito em texto', async () => {
    const base = decision()
    mockApi({ plan: overdraftPlan(), overview: withDecision({ recovery: { ...base.recovery, band: 'Met' } }) }); renderPage()
    expect(text(await screen.findByLabelText('Cheque especial'))).toContain('✓ Meta cumprida')
    cleanup()
    mockApi({ plan: overdraftPlan(), overview: withDecision({ recovery: { ...base.recovery, band: 'Critical' } }) }); renderPage()
    await waitFor(() => expect(text(screen.getByLabelText('Cheque especial'))).toContain('Abaixo da meta'))
  })

  it('meta pendente por cobertura insuficiente diz "Aguardando dados para definir a meta" com o motivo, sem valor inventado', async () => {
    const base = decision()
    mockApi({ plan: overdraftPlan(), overview: withDecision({ recovery: { ...base.recovery, state: 'Pending', reason: 'CardCoverageIncomplete', target: null, projectedRecovery: null, gapToTarget: null } }) }); renderPage()
    const overdraft = await screen.findByLabelText('Cheque especial')
    await waitFor(() => expect(text(overdraft)).toContain('Aguardando dados para definir a meta: parte das faturas dos cartões ainda é estimativa ou aguarda o fechamento pelo banco.'))
    expect(text(overdraft)).not.toContain('Meta cumprida'); expect(text(overdraft)).not.toMatch(/Meta do mês\s*R\$/)
  })

  it('o orçamento PF diz que considera todas as contas PF, e o orçamento detalha realizado, comprometido e estimado', async () => {
    mockApi(); renderPage()
    const budget = await findCard('Orçamento mensal')
    await waitFor(() => expect(text(budget)).toContain('O orçamento PF considera todas as contas PF, independentemente da conta escolhida no topo.'))
    expect(text(within(budget).getByLabelText('Composição de Cartões de crédito'))).toBe('Consumo até hojeR$ 2.000,00Consumo comprometidoR$ 500,00Consumo estimadoR$ 1.000,00')
  })
})

describe('Visão Geral — resumo do mês no topo (T14.3)', () => {
  const summary = () => card('Resumo do mês')

  it('num mês futuro mostra o saldo com que o mês começa no lugar do saldo do banco e as receitas e o consumo previstos', async () => {
    const future = { ...monthlyResult, periodKind: 'Future' as const, budget: { income: '0.00', consumption: '0.00', realized: null, projected: '1300.00', projectedIncome: '9300.00', projectedConsumption: '8000.00' } }
    mockApi({ plan: plan({ periodKind: 'Future', situation: { ...planActual.situation, projectedOpening: '-8106.15' } }), overview: withSummary({ monthlyResult: future }) }); renderPage('2099-01')
    const region = await screen.findByRole('region', { name: 'Resumo do mês' })
    expect(within(region).queryByRole('article', { name: 'Saldo atual' })).toBeNull() // nem durante o carregamento
    const opening = await within(region).findByRole('article', { name: 'Saldo projetado no fim de dezembro' })
    await waitFor(() => expect(within(movement()).getByRole('article', { name: 'Receitas previstas' })).toBeTruthy())
    await waitFor(() => expect(text(opening)).toContain('-R$ 8.106,15')); expect(text(opening)).toContain('Em 31/12/2098 · saldo com que janeiro começa')
    const top = movement()
    // FINUX-10/21: o card é o resultado orçamentário, com o período e o valor previsto do servidor.
    expect(text(top)).toContain('01 a 31/01/2099 · previsto'); expect(text(within(top).getByRole('article', { name: 'Receitas menos consumo' }))).toContain('Receitas menos consumo+R$ 1.300,00')
    expect(within(summary()).queryByRole('article', { name: 'Saldo atual' })).toBeNull()
    expect(text(within(top).getByRole('article', { name: 'Receitas previstas' }))).toContain('R$ 9.300,00')
    expect(text(within(top).getByRole('article', { name: 'Consumo previsto' }))).toContain('R$ 8.000,00')
    expect(within(top).queryByRole('article', { name: 'Receitas recebidas' })).toBeNull(); expect(within(top).queryByRole('article', { name: 'Consumo até hoje' })).toBeNull()
  })

  it('num mês encerrado mostra o saldo de abertura e o de fechamento do mês, não o saldo de hoje do banco', async () => {
    const past = { ...monthlyResult, periodKind: 'Past' as const }
    mockApi({ plan: plan({ periodKind: 'Past', situation: { ...planActual.situation, projectedOpening: '2500.00', projectedClosing: '-13061.97' } }), overview: withSummary({ monthlyResult: past }) }); renderPage('2026-08')
    const region = await screen.findByRole('region', { name: 'Resumo do mês' })
    expect(within(region).queryByRole('article', { name: 'Saldo atual' })).toBeNull() // nem durante o carregamento
    const opening = await within(region).findByRole('article', { name: 'Saldo de abertura' })
    await waitFor(() => expect(text(opening)).toContain('R$ 2.500,00')); expect(text(opening)).toContain('Em 01/08/2026 · calculado pelos lançamentos')
    const closing = within(summary()).getByRole('article', { name: 'Saldo no fechamento' })
    expect(text(closing)).toContain('-R$ 13.061,97'); expect(text(closing)).toContain('Em 31/08/2026 · calculado pelos lançamentos')
    expect(within(summary()).queryByRole('article', { name: 'Saldo atual' })).toBeNull()
  })

  it('na conta PF, o repasse recebido da PJ é receita: aparece separado das receitas próprias, que são a diferença exata', async () => {
    const transfers = { state: 'Complete' as const, received: '0.00', sent: '0.00', net: '0.00', count: 1, items: [], receivedFromPj: '15000.00' }
    mockApi({ overview: withSummary({ transfers, monthlyResult: { ...monthlyResult, budget: { ...monthlyResult.budget, income: '16960.49' } } }) }); renderPage()
    await loaded()
    expect(text(within(movement()).getByRole('article', { name: 'Receitas recebidas' }))).toBe('Receitas recebidasR$ 16.960,49Ver itens ›')
    expect(text(within(movement()).getByRole('group', { name: 'Composição das receitas' }))).toBe('Repasses da PJR$ 15.000,00Receitas própriasR$ 1.960,49')
  })

  it('mostra as entradas que não são receita (resgate, crédito para Pix) à parte, sem somá-las às receitas', async () => {
    const transfers = { state: 'Complete' as const, received: '0.00', sent: '0.00', net: '0.00', count: 1, items: [], nonRevenue: '1236.10' }
    mockApi({ overview: withSummary({ transfers }) }); renderPage()
    await loaded()
    expect(text(within(movement()).getByRole('article', { name: 'Receitas recebidas' }))).toBe('Receitas recebidasR$ 450,00Ver itens ›')
    expect(text(within(movement()).getByRole('article', { name: 'Entradas que não são receita' }))).toContain('R$ 1.236,10')
  })

  it('a barra única divide receitas e consumo pelos valores exatos do servidor, sem as entradas que não são receita', async () => {
    const transfers = { state: 'Complete' as const, received: '0.00', sent: '0.00', net: '0.00', count: 1, items: [], nonRevenue: '1236.10' }
    mockApi({ overview: withSummary({ transfers }) }); renderPage()
    await loaded()
    const bar = movement().querySelector('.ov-movement__bar')!
    expect([...bar.children].map(part => (part as HTMLElement).style.flexGrow)).toEqual(['450', '1200'])
    expect(bar.getAttribute('aria-hidden')).toBe('true') // os dois valores estão escritos ao lado
  })

  it('sem um dos valores, com consumo negativo ou com os dois zerados não há barra, e os valores continuam ditos', async () => {
    for (const [income, consumption, expected] of [[null, '1200.00', 'Indisponível'], ['450.00', '-10.00', '-R$ 10,00'], ['0.00', '0.00', 'R$ 0,00']] as const) {
      cleanup()
      mockApi({ overview: withSummary({ monthlyResult: { ...monthlyResult, budget: { ...monthlyResult.budget, income, consumption } } }) }); renderPage()
      await loaded()
      expect(text(movement())).toContain(expected)
      expect(movement().querySelector('.ov-movement__bar')).toBeNull()
    }
  })

  it('sem entradas que não são receita, a linha delas não aparece', async () => {
    const transfers = { state: 'Complete' as const, received: '0.00', sent: '0.00', net: '0.00', count: 0, items: [], nonRevenue: '0.00' }
    mockApi({ overview: withSummary({ transfers }) }); renderPage()
    await loaded()
    expect(within(movement()).queryByRole('article', { name: 'Entradas que não são receita' })).toBeNull()
  })

  it('sem repasse da PJ (consolidado ou nada recebido), as receitas aparecem sem a linha do repasse', async () => {
    for (const receivedFromPj of [null, '0.00']) {
      cleanup()
      mockApi({ overview: withSummary({ transfers: { state: 'Complete', received: '0.00', sent: '0.00', net: '0.00', count: 0, items: [], receivedFromPj } }) }); renderPage()
      await loaded()
      expect(text(within(movement()).getByRole('article', { name: 'Receitas recebidas' }))).toBe('Receitas recebidasR$ 450,00Ver itens ›')
    }
  })

  it('mostra saldo atual, projetado e resultado no topo e a movimentação em seguida; no celular, o orçamento PF com a barra e "Restam"', async () => {
    mockApi(); renderPage()
    await loaded()
    const top = summary()
    expect(within(top).getAllByRole('article')).toHaveLength(3)
    expect(text(within(top).getByRole('article', { name: 'Saldo atual' }))).toBe('Saldo atual-R$ 1.000,00No banco, 04/11 às 09:00')
    await waitFor(() => expect(text(within(top).getByRole('article', { name: 'Saldo bancário projetado' }))).toBe('Saldo bancário projetadoR$ 1.200,00Em 31/10/2026Ver itens ›'))
    // Mês corrente: o resultado de caixa do topo é o projetado até o fim do mês; o orçamentário, ao lado, é o realizado até hoje, e cada um diz o seu período.
    expect(text(within(top).getByRole('article', { name: 'Resultado de caixa projetado' }))).toContain('01 a 31/10/2026 · ')
    expect(text(movement())).toContain('01 a 16/10/2026 · realizado até hoje')
    expect(text(within(movement()).getByRole('article', { name: 'Receitas menos consumo' }))).toBe('Receitas menos consumo-R$ 750,00O de caixa usa a data em que o dinheiro sai da conta; este, a data da compra no cartão.')
    expect(text(within(movement()).getByRole('article', { name: 'Receitas recebidas' }))).toContain('R$ 450,00')
    expect(text(within(movement()).getByRole('article', { name: 'Consumo até hoje' }))).toContain('R$ 1.200,00')
    cleanup(); phone(); mockApi(); renderPage(); await loaded()
    const budget = budgetTop()
    expect(text(budget)).toContain('60,0% da meta'); expect(text(budget)).toContain('R$ 7.500,00Consumo projetado · Meta de R$ 12.500,00'); expect(text(budget)).toContain('Restam R$ 5.000,00')
    expect(text(budget)).toContain('Realizado R$ 5.000,00'); expect(text(budget)).toContain('Ainda previsto R$ 2.500,00')
    expect(within(budget).getByRole('progressbar').getAttribute('aria-valuenow')).toBe('60'); expect(budget.querySelector('.budget-bar__over')).toBeNull()
    fireEvent.click(within(budget).getByRole('button', { name: 'Ver orçamento ›' })); expect(navigations.at(-1)).toEqual({ section: 'budgets', context: { competence: '2026-10' } })
  })

  it('meta ultrapassada: o excesso ocupa a sua parte da barra e é dito em texto; sem meta não inventa percentual; o consumo não é chamado de saída de caixa', async () => {
    phone()
    const base = budgetControl()
    mockApi({ overview: withSummary({ pfBudgetControl: budgetControl({ scopeKind: 'pf', total: { ...base.total, realized: '12730.47', projected: '15260.40', status: 'Exceeded', excess: '2760.40', margin: '0.00', projectedPercent: '122.1' } }) }) }); renderPage()
    await loaded()
    await waitFor(() => expect(text(budgetTop())).toContain('R$ 2.760,40 acima da meta'))
    expect(text(budgetTop())).toContain('122,1% da meta'); expect(text(budgetTop())).toContain('Ainda previsto R$ 2.529,93'); expect(budgetTop().querySelector('.budget-bar__legend .budget-bar__projected')).toBeNull()
    const bar = within(budgetTop()).getByRole('progressbar')
    expect(bar.style.getPropertyValue('--bar-whole')).toBe('15260.40') // a barra inteira é o projetado; a meta é o corte
    expect((bar.querySelector('.budget-bar__over') as HTMLElement).style.getPropertyValue('--bar-part')).toBe('12500.00')
    expect(text(budgetTop())).not.toContain('Restam'); expect(text(movement())).not.toMatch(/Saídas de caixa/)
    cleanup()
    mockApi({ overview: withSummary({ pfBudgetControl: budgetControl({ scopeKind: 'pf', state: 'TargetNotDefined', total: { ...base.total, targetDefined: false, target: null, margin: null, excess: null, projectedPercent: null, status: 'NoTarget' } }) }) }); renderPage()
    await waitFor(() => expect(text(budgetTop())).toContain('Meta não configurada'))
    expect(text(budgetTop())).not.toMatch(/%/); expect(within(budgetTop()).queryByRole('progressbar')).toBeNull()
  })

  it('o resultado de caixa, a composição e o cheque especial ficam logo abaixo, recolhidos, e abrem pelo resumo', async () => {
    mockApi(); renderPage()
    await loaded()
    const more = screen.getByText('Conciliação do caixa').closest('details')!
    expect(more.open).toBe(false); expect(text(more.querySelector('summary'))).toBe('Conciliação do caixa')
    expect(more.querySelector('.ov-result')).toBeTruthy(); expect(more.querySelector('.ov-composition')).toBeTruthy(); expect(more.querySelector('.ov-balance-card')).toBeTruthy()
  })

  it('carregando: esqueletos nos indicadores, sem valor; erro: só o resumo recarrega', async () => {
    vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => {})))
    renderPage()
    expect(summary().querySelectorAll('.ov-skeleton').length).toBeGreaterThan(0); expect(text(summary())).not.toMatch(/R\$/)
    cleanup(); vi.unstubAllGlobals()
    mockApi({ overview: new Response('{}', { status: 500 }) }); renderPage()
    expect(await within(summary()).findByRole('button', { name: 'Recarregar o resumo' })).toBeTruthy()
  })
})

describe('Visão Geral — origem e atualização dos valores', () => {
  const resumo = () => card('Resumo do mês')
  const withSource = (resumoSource: BankSource | null, pfSource: BankSource | null, extra: Partial<BudgetControl> = {}) => {
    const base = decision()
    return withSummary({ decision: { ...base, context: { ...base.context, lastSyncedAt: null, source: resumoSource } }, pfBudgetControl: budgetControl({ scopeKind: 'pf', dataUpdatedAt: null, source: pfSource, ...extra }) })
  }
  const src = (accounts: number, integrated: number, synced: number, oldestSyncAt: string | null): BankSource => ({ accounts, integrated, synced, oldestSyncAt })

  it('recorte misto diz que o horário é das contas integradas e da mais antiga; todas integradas dispensa o prefixo; nada diz "Atualizado em"', async () => {
    mockApi({ overview: withSource(src(3, 2, 2, '2026-10-14T17:05:00Z'), src(1, 1, 1, '2026-10-14T16:30:00Z')) }); renderPage()
    await loaded()
    expect(text(await openQuality())).toContain('Contas integradas · Sincronização bancária mais antiga em 14/10 às 14:05')
    expect(screen.getByRole('button', { name: /^Sincronização mais antiga 14\/10\/2026 às 14:05/ })).toBeTruthy() // o selo e a linha dizem o mesmo horário
    expect(text(card('Orçamento mensal'))).toContain('Sincronização bancária em 14/10 às 13:30')
    expect(text(card('Orçamento mensal'))).not.toContain('Contas integradas ·')
    expect(text(card('Orçamento mensal'))).toContain('o disponível e os percentuais consideram o projetado')
    expect(text(resumo())).not.toContain('Atualizado em')
  })

  it('só contas manuais: sem linha de sincronização; integração sem sincronização e origem desconhecida: atualização indisponível', async () => {
    mockApi({ overview: withSource(src(2, 0, 0, null), src(2, 0, 0, null)) }); renderPage()
    await loaded()
    await waitFor(() => expect(text(card('Orçamento mensal'))).toContain('Consultado às '))
    for (const block of [(await openQuality()).querySelector('.ov-source')!, card('Orçamento mensal')]) { expect(text(block)).not.toContain('Sincronização bancária'); expect(text(block)).not.toContain('Atualização da origem indisponível') }
    cleanup()
    mockApi({ overview: withSource(src(1, 1, 0, null), src(2, 1, 0, null)) }); renderPage()
    await loaded()
    expect(text(await openQuality())).toContain('Atualização da origem indisponível · integração sem sincronização bancária registrada')
    expect(text(card('Orçamento mensal'))).toContain('Atualização da origem indisponível · contas integradas sem sincronização bancária registrada')
    cleanup()
    mockApi({ overview: withSource(null, null) }); renderPage()
    await loaded()
    expect(text((await openQuality()).querySelector('.ov-source'))).toContain('Atualização da origem indisponível')
    expect(text(card('Orçamento mensal'))).toContain('Atualização da origem indisponível')
  })

  it('horário bancário, horário da consulta e cobertura parcial são informações distintas, cada uma com o seu rótulo', async () => {
    const base = budgetControl()
    mockApi({ overview: withSource(src(2, 2, 2, '2026-10-14T17:05:00Z'), src(2, 2, 2, '2026-10-14T16:30:00Z'), { state: 'Partial', outsideCards: { ...base.outsideCards, reasons: ['MissingPayerAccount'] } }) }); renderPage()
    await loaded()
    const budget = card('Orçamento mensal')
    await waitFor(() => expect(text(budget)).toContain('Dado parcial. Há cartão sem conta pagadora: a fatura dele não entra no orçamento PF'))
    expect(text(budget)).toContain('Sincronização bancária mais antiga em 14/10 às 13:30'); expect(text(budget)).toMatch(/Consultado às \d{2}:\d{2} \(chegada da resposta\)/)
    expect(budget.querySelector('.operational-feedback--partial')?.textContent).not.toContain('Sincronização'); expect(budget.querySelector('.ov-source')?.textContent).not.toContain('Cobertura')
  })

  it('cobertura parcial, meta ausente, meta zero e falha ficam distintas', async () => {
    phone()
    const base = budgetControl()
    mockApi({ overview: withSummary({ pfBudgetControl: budgetControl({ scopeKind: 'pf', total: { ...base.total, target: '0.00', targetDefined: true, projectedPercent: null, status: 'Exceeded', excess: '100.00', margin: '0.00' } }) }) }); renderPage()
    await waitFor(() => expect(text(budgetTop())).toContain('Meta definida em R$ 0,00'))
    expect(text(budgetTop())).not.toContain('Meta não configurada')
    cleanup()
    mockApi({ overview: withSummary({ pfBudgetControl: budgetControl({ scopeKind: 'pf', state: 'TargetNotDefined', total: { ...base.total, targetDefined: false, target: null, margin: null, excess: null, projectedPercent: null, status: 'NoTarget' } }) }) }); renderPage()
    await waitFor(() => expect(text(budgetTop())).toContain('Meta não configurada'))
    expect(text(budgetTop())).not.toContain('Dado parcial')
    cleanup()
    mockApi({ overview: new Response('{}', { status: 500 }) }); renderPage()
    expect(await within(card('Orçamento mensal')).findByRole('button', { name: 'Recarregar' })).toBeTruthy()
    expect(text(card('Orçamento mensal'))).not.toContain('Sincronização bancária'); expect(text(card('Orçamento mensal'))).not.toContain('Dado parcial')
  })

  it('ao trocar a competência o bloco volta a carregar e não mistura horário nem valores do recorte anterior', async () => {
    mockApi({ overview: withSource(src(2, 2, 2, '2026-10-14T17:05:00Z'), src(2, 2, 2, '2026-10-14T16:30:00Z')) }); renderPage()
    await loaded()
    expect(text(await openQuality())).toContain('Sincronização bancária mais antiga em 14/10 às 14:05')
    vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => {})))
    fireEvent.change(screen.getByLabelText('Competência'), { target: { value: '2026-09' } })
    await waitFor(() => expect(resumo().querySelectorAll('.ov-skeleton').length).toBeGreaterThan(0))
    expect(screen.queryByText(/mais antiga em 14\/10/)).toBeNull(); expect(text(resumo())).not.toMatch(/R\$/)
    expect(text(card('Orçamento mensal'))).not.toContain('Sincronização bancária'); expect(text(card('Orçamento mensal'))).toContain('Setembro de 2026')
  })
})

describe('Visão Geral — saúde da automação bancária', () => {
  const connection = (id: string, label: string, state: SyncHealthState, reason: string | null, extra: Record<string, unknown> = {}) => ({
    connectionId: id, label, status: state === 'Blocked' ? 'ConsentExpired' : state === 'NeedsAttention' ? 'Failed' : state === 'AwaitingFirstImport' ? 'NeverSynced' : 'Completed',
    lastSuccessAt: state === 'AwaitingFirstImport' ? null : '2026-10-14T17:05:00Z', lastAttemptAt: '2026-10-14T17:05:00Z', nextAttemptAt: null, consentExpiringSoon: false, stale: false,
    health: { state, reason, lastSuccessAt: state === 'AwaitingFirstImport' ? null : '2026-10-14T17:05:00Z', overdueSince: state === 'Delayed' ? '2026-10-16T05:05:00Z' : null }, ...extra,
  })
  const withSync = (connections: ReturnType<typeof connection>[], health: PlanSync['health']) => plan({
    sync: { autoEnabled: true, autoIntervalHours: 24, oldestSuccessAt: '2026-10-14T17:05:00Z', latestSuccessAt: '2026-10-14T17:05:00Z', sameMoment: true, stale: false, state: 'Completed', nextAttemptAt: null, connections, health },
  })
  const healthLine = () => document.querySelector<HTMLElement>('.ov-health')
  /** A saúde da sincronização fica no selo de qualidade do cabeçalho (V3): abre o painel do selo. */
  const openQuality = async () => { fireEvent.click(await screen.findByRole('button', { name: /^(Sincronização bancária|Banco sincronizado|Sem )/ })); return screen.getByRole('dialog', { name: 'Qualidade dos dados' }) }

  it('FINUX-36: o selo mostra o horário das contas do recorte, não o da conexão sincronizada por último', async () => {
    const base = decision()
    mockApi({ plan: withSync([connection('c1', 'Banco A', 'UpToDate', null)], { state: 'UpToDate', connections: 1, inState: 1, upToDate: 1, affectedConnectionIds: [] }),
      overview: withDecision({ context: { ...base.context, source: { accounts: 1, integrated: 1, synced: 1, oldestSyncAt: '2026-10-14T13:33:00Z' } } }) }); renderPage()
    expect(await screen.findByRole('button', { name: /^Banco sincronizado 14\/10\/2026 às 10:33/ })).toBeTruthy()
    expect(screen.queryByRole('button', { name: /14:05/ })).toBeNull() // horário da conexão (17:05 UTC) não é o dos dados exibidos
    // No celular o selo é curto, para caber em uma linha.
    cleanup(); vi.stubGlobal('matchMedia', () => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() })); renderPage()
    expect(await screen.findByRole('button', { name: /^Sincronizado 14\/10 às 10:33/ })).toBeTruthy()
  })

  it('enquanto carrega, cartões de saldo e gráfico já têm a estrutura final, sem nenhum valor no texto', () => {
    vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => {}))); const { unmount } = renderPage('2099-01')
    const reserves = [...document.querySelectorAll('.ov-kpi-card .ov-skeleton--text')]
    expect(reserves).toHaveLength(6) // valor e texto de apoio de cada um dos três
    expect(reserves[5].getAttribute('data-like')).toContain('saldo inicial de') // o que quebra em mais linhas
    const trend = document.querySelector('.ov-trend')!
    for (const part of ['.ov-trend__plot', '.ov-trend__axis', '.ov-trend__details-reserve', '.ov-trend__minimum']) expect(trend.querySelector(part)).not.toBeNull()
    expect(document.querySelector('.ov-dashboard-lead')!.textContent).not.toMatch(/R\$/)
    expect([...document.querySelectorAll('.ov-skeleton')].every(item => item.getAttribute('aria-hidden') === 'true')).toBe(true)
    unmount(); renderPage('2020-01')
    expect(document.querySelector('.ov-trend__minimum')).toBeNull() // mês encerrado não mostra o menor saldo previsto
  })

  it('FINUX-38: avisa que está pronta uma vez, só depois da Visão Geral e dos seis meses, mesmo com falha', async () => {
    const answers: { url: string; fail: () => void }[] = []; const onReady = vi.fn()
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => new Promise<Response>(resolve => { answers.push({ url: String(input), fail: () => resolve(new Response('{}', { status: 500 })) }) })))
    const fail = async (part: string) => { await waitFor(() => expect(answers.some(item => item.url.includes(part))).toBe(true)); answers.filter(item => item.url.includes(part)).forEach(item => item.fail()) }
    const selection: OverviewSelection = { competence: '2026-10', scope: { kind: 'primary' } }
    render(<Overview workspaceId="w" selection={selection} onSelectionChange={() => {}} onNavigate={() => {}} onReady={onReady} />)
    await fail('/financial-dashboard/overview'); await waitFor(() => expect(answers.some(item => item.url.includes('six-months'))).toBe(true))
    expect(onReady).not.toHaveBeenCalled()
    await fail('six-months'); await waitFor(() => expect(onReady).toHaveBeenCalledTimes(1))
  })

  it('enquanto carrega, o lugar do selo já existe e não afirma nada; se tudo falhar, ele sai', async () => {
    vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => {}))); renderPage()
    const place = document.querySelector('.ov-quality-badge')!
    expect(place.querySelector('.ov-skeleton')).not.toBeNull(); expect(text(place)).toBe('')
    cleanup(); vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(new Response('{}', { status: 500 })))); renderPage()
    await waitFor(() => expect(document.querySelector('.ov-quality-badge')).toBeNull())
  })

  it('em dia: estado em texto, sem ação e sem aviso de impacto', async () => {
    mockApi({ plan: withSync([connection('c1', 'Banco A', 'UpToDate', null)], { state: 'UpToDate', connections: 1, inState: 1, upToDate: 1, affectedConnectionIds: [] }) }); renderPage()
    await loaded(); await openQuality()
    await waitFor(() => expect(healthLine()).not.toBeNull())
    expect(text(healthLine())).toContain('Em dia')
    expect(within(healthLine()!).queryByRole('button')).toBeNull()
    expect(text(healthLine())).not.toContain('desatualizados')
  })

  it('atrasada: motivo, impacto confirmado e "Ver automação" abrindo só a conexão afetada, sem sincronizar', async () => {
    mockApi({ plan: withSync([connection('c1', 'Banco A', 'UpToDate', null), connection('c2', 'Banco B', 'Delayed', 'ImportOverdue')], { state: 'Delayed', connections: 2, inState: 1, upToDate: 1, affectedConnectionIds: ['c2'] }) }); renderPage()
    await loaded(); await openQuality()
    await waitFor(() => expect(healthLine()).not.toBeNull())
    expect(screen.getByRole('button', { name: /^Sincronização bancária: Atrasada · 1 de 2 conexões/ }).getAttribute('aria-expanded')).toBe('true') // o selo diz o estado sem abrir
    expect(text(healthLine())).toContain('Atrasada · 1 de 2 conexões · Banco B'); expect(text(healthLine())).not.toContain('Banco A')
    expect(text(healthLine())).toContain('A importação esperada até'); expect(text(healthLine())).toContain('Os movimentos das contas desta conexão podem estar desatualizados.')
    navigations.length = 0; const before = calls.length
    fireEvent.click(within(healthLine()!).getByRole('button', { name: 'Ver automação' }))
    expect(navigations).toEqual([{ section: 'automation', context: { automationTab: 'connections', connectionIds: ['c2'] } }])
    expect(calls.slice(before).filter(url => url.includes('/sync'))).toEqual([])
  })

  it('bloqueada: a linha só diz o estado e o aviso fica em "Próximas ações", sem repetir motivo nem ação', async () => {
    mockApi({ plan: withSync([connection('c1', 'Banco A', 'Blocked', 'ConsentExpired')], { state: 'Blocked', connections: 1, inState: 1, upToDate: 0, affectedConnectionIds: ['c1'] }) }); renderPage()
    await loaded(); await openQuality()
    await waitFor(() => expect(healthLine()).not.toBeNull())
    expect(text(healthLine())).toContain('Bloqueada · Banco A'); expect(text(healthLine())).not.toContain('autorização'); expect(within(healthLine()!).queryByRole('button')).toBeNull()
    // O item de intervenção vem à frente dos demais excessos de orçamento (logo depois dos riscos de caixa) e aparece uma única vez, na página ou no sino.
    const bell = await openBell(card('Próximas ações'))
    await waitFor(() => expect(within(bell).getAllByText(/Autorização do banco expirada · Banco A/).length).toBe(1))
    const order = within(bell).getAllByRole('listitem').filter(li => li.classList.contains('ov-alert')).map(li => text(li))
    expect(order.findIndex(line => /Autorização do banco expirada/.test(line))).toBeLessThan(order.findIndex(line => /Atenção/.test(line) && !/Autorização/.test(line)))
  })

  it('primeira importação pendente e automação desativada têm estados próprios, mesmo sem importação anterior', async () => {
    mockApi({ plan: withSync([connection('c1', 'Banco A', 'AwaitingFirstImport', 'NoImportYet')], { state: 'AwaitingFirstImport', connections: 1, inState: 1, upToDate: 0, affectedConnectionIds: ['c1'] }) }); renderPage()
    await loaded(); await openQuality()
    await waitFor(() => expect(healthLine()).not.toBeNull())
    expect(text(healthLine())).toContain('Aguardando primeira importação · Banco A'); expect(text(healthLine())).toContain('Nenhuma importação foi concluída ainda.')
    expect(text(healthLine())).not.toContain('desatualizados'); expect(within(healthLine()!).getByRole('button', { name: 'Ver automação' })).toBeTruthy()
    cleanup()
    mockApi({ plan: withSync([connection('c1', 'Banco A', 'AutomationDisabled', 'AutomationPaused')], { state: 'AutomationDisabled', connections: 1, inState: 1, upToDate: 0, affectedConnectionIds: ['c1'] }) }); renderPage()
    await loaded(); await openQuality()
    await waitFor(() => expect(text(healthLine())).toContain('Automação desativada · Banco A'))
    expect(text(healthLine())).toContain('pausada'); expect(text(healthLine())).not.toContain('Atrasada')
  })

  it('servidor sem o contrato de saúde não mostra a linha nova e mantém o comportamento anterior', async () => {
    mockApi({ plan: withSync([connection('c1', 'Banco A', 'UpToDate', null, { health: undefined })], undefined) }); renderPage()
    await loaded(); await openQuality()
    expect(healthLine()).toBeNull()
  })
})

it('mostra o fluxo PF e PJ da competência escolhida com o repasse incluído nas entradas PF', async () => {
  const fixture = projectionMonth('2026-12', 'Current')
  mockApi({ evolution: { ...sixMonths, integrated: {
    incomeForecastActive: true, pjAccountId: 'pj', pjAccountName: 'Itaú PJ',
    pfAccountId: 'pf', pfAccountName: 'Itaú PF', recoveryOverPeriod: null,
    months: [{
      competence: '2026-12', periodKind: 'Future', pj: { ...fixture.pj, pendingIncome: '15200.00' },
      income: { ...fixture.income, workedCompetence: '2026-11', billableDays: 19, expectedGross: '15200.00' },
      transfers: { ...fixture.transfers, autoProjectedPjToPf: '9317.13', otherPfTransfersIn: '0.00',
        automaticTransfers: [{ date: '2026-12-10', amount: '9317.13', windowEnd: '2027-01-09',
          minimumBalanceDate: '2026-12-31', minimumBalance: '10989.13', taxReserve: '1672.00', operationalReserve: '0.00',
          receipt: '15200.00', monthExpenses: '2260.00', limitedByBalance: true }] },
      cards: planActual.cards, complete: true, quality: [],
      pf: { opening: '-13726.12', closing: '-15676.53', entries: '1900.00', exits: '13167.54', result: '-11267.54',
        fixedPending: '3187.67', cardsOutstanding: '5779.87', otherPending: '4200.00', transfersIn: '9317.13' },
      overdraft: { limit: '16100.00', usedStart: '13726.12', usedEnd: '15676.53', available: '423.47',
        excess: '0.00', recovery: '-1950.41', target: null, targetState: 'None', achievementPercent: null },
      monthlyCash: { pjIncome: '15200.00', pjExpenses: '2260.00', pfIncome: '1900.00', pfTransfersIn: '9317.13',
        pfTransfersOut: '0.00', pfEntries: '11217.13', pfExpenses: '13167.54', pfResult: '-1950.41', expenseDetails: {
          realized: '0.00', ordinaryPending: '0.00', debtPending: '3187.67', cardPending: '5779.87', bankPendingUncovered: '4200.00',
          otherPending: '0.00', bankPendingAmbiguous: '120.00', bankDebits: [
            { id: 'pend', date: '2026-12-15', amount: '4200.00', description: 'Débito', state: 'Uncovered', coveredBy: null, candidateCount: 0 },
            { id: 'amb', date: '2026-12-16', amount: '120.00', description: 'Em análise', state: 'Ambiguous', coveredBy: null, candidateCount: 2 },
          ],
        } },
    }],
  } } })
  renderPage('2026-12')

  const cash = await findCard('Fluxo de caixa PF e PJ')
  const metric = async (name: string) => text(await within(cash).findByRole('article', { name }))
  expect(await metric('Recebimentos PJ previstos')).toContain('R$ 15.200,00')
  expect(await metric('Recebimentos PJ previstos')).toContain('Novembro de 2026 trabalhado')
  expect(await metric('Recebimentos PJ previstos')).toContain('19 dias faturáveis × 8 h/dia × R$ 100,00/h')
  const entries = await within(cash).findByRole('article', { name: 'Entradas PF para pagar despesas' })
  const breakdown = within(entries).getByText(/Transferências recebidas PF/)
  fireEvent.click(breakdown)
  expect(breakdown.closest('details')?.open).toBe(true)
  expect(text(entries)).toContain('Repasses PJ → PF projetados automaticamente: R$ 9.317,13')
  // Fórmula do repasse (recebimento − imposto sobre o recebimento do mês anterior − despesas PJ do mês) e, como passou do que a PJ pode ceder, o limite pelo saldo.
  expect(text(entries)).toContain('Recebimento PJ R$ 15.200,00 − imposto sobre o recebimento do mês anterior R$ 1.672,00 − despesas PJ do mês R$ 2.260,00')
  expect(text(entries)).toContain('Limitado ao que a PJ pode ceder sem ficar abaixo das reservas.')
  expect(text(entries)).toContain('Saldo PJ nesse dia: R$ 10.989,13')
  expect(text(entries)).toContain('Reserva tributária aplicável: R$ 1.672,00')
  expect(await metric('Entradas PF para pagar despesas')).toContain('R$ 11.217,13')
  expect(await metric('Entradas PF para pagar despesas')).toContain('R$ 9.317,13')
  expect(await metric('Despesas PF')).toContain('R$ 13.167,54')
  expect(await metric('Despesas PJ')).toContain('R$ 2.260,00')
  expect(await metric('Recuperação do cheque especial PF')).toContain('-R$ 1.950,41')
  expect(await metric('Resultado de caixa PF do mês')).toContain('-R$ 15.676,53')
  expect(calls.some(url => url.includes('/six-months?from=2026-12'))).toBe(false)
  fireEvent.click(within(cash).getByText('Comparar compromissos PF por mês'))
  const audit = await within(cash).findByRole('region', { name: 'Compromissos PF por mês' })
  expect(calls.some(url => url.includes('/six-months?from=2026-12'))).toBe(true)
  fireEvent.click(within(audit).getByRole('button', { name: '2026-12' }))
  expect(navigations.at(-1)).toEqual({ section: 'calendar', context: { month: '2026-12', calendarAccount: 'pf' } })
  fireEvent.click(within(cash).getByText('Conferir débitos bancários pendentes'))
  expect(within(cash).getByText(/R\$ 4\.200,00 · Incluído uma vez no caixa/)).toBeTruthy()
  expect(within(cash).getByText(/R\$ 120,00 · Em análise, fora do total/)).toBeTruthy()
})
