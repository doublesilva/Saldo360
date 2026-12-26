import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import { PersonalFinance } from './PersonalFinance'
import { preloadScreens } from './screens'

// Cada tela é um arquivo à parte: já baixadas, trocam na hora, como no site depois da abertura. O primeiro carregamento é testado em screenLoading.test.tsx.
beforeAll(preloadScreens, 60_000)

const ACCOUNT = '3f2b8c1e-5a47-4d0e-9b61-0c7d2a9e4f10'
const account = { id: ACCOUNT, name: 'Conta Teste', isActive: true, isPrimary: true, financialScope: 'PF', type: 'Checking' }

function mockApi(accounts: unknown[] = [account]) {
  const calls: string[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input); calls.push(url)
    if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
    if (url === '/api/me/financial-workspace') return Response.json({ id: 'personal-a', ownerUserId: 'a', name: 'Personal', type: 'Personal', isActive: true })
    if (url.includes('/accounts?includeInactive=true')) return Response.json(accounts)
    if (url.includes('/categories')) return Response.json([])
    if (url.includes('/credit-cards')) return Response.json([])
    if (url.includes('/financial-entries?')) return Response.json({ items: [], totalCount: 0, pageSize: 25, groups: [] })
    if (url.includes('/planned-transactions?')) return Response.json({ items: [], page: 1, pageSize: 20, totalCount: 0 })
    if (url.includes('/debts?') || url.includes('/recurrences?')) return Response.json([])
    return new Response('{}', { status: 503 })
  }))
  return calls
}
const path = () => window.location.pathname + window.location.search
const open = (url: string) => window.history.replaceState(null, '', url)

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

describe('rotas — a tela e os filtros ficam na URL', () => {
  it('abrir a Agenda pelo menu muda a URL, marca o menu e grava o recorte', async () => {
    mockApi(); render(<PersonalFinance />)
    fireEvent.click(await screen.findByRole('button', { name: 'Agenda' }))
    expect(await screen.findByRole('heading', { name: 'Agenda' })).toBeTruthy()
    await waitFor(() => expect(path()).toMatch(/^\/agenda\?competencia=\d{4}-\d{2}/))
    expect(screen.getByRole('button', { name: 'Agenda' }).getAttribute('aria-current')).toBe('page')
  })

  it('link direto para a Agenda restaura competência, conta e tipo de evento', async () => {
    mockApi(); open(`/agenda?competencia=2026-09&conta=${ACCOUNT}&tipo=Expense`)
    render(<PersonalFinance />)
    expect(await screen.findByText('Setembro de 2026')).toBeTruthy()
    await waitFor(() => expect((screen.getByLabelText('Conta') as HTMLSelectElement).value).toBe(ACCOUNT))
    expect((screen.getByLabelText('Tipo') as HTMLSelectElement).value).toBe('Expense')
    expect(path()).toBe(`/agenda?competencia=2026-09&conta=${ACCOUNT}&tipo=Expense`)
  })

  it('Próximos meses, na Agenda, abre a Projeção em Futuro na mesma conta', async () => {
    mockApi(); open(`/agenda?competencia=2026-09&conta=${ACCOUNT}`)
    render(<PersonalFinance />)
    fireEvent.click(await screen.findByRole('button', { name: 'Próximos meses' }))
    await waitFor(() => expect(path()).toMatch(new RegExp(`^/planejamento\\?aba=projecao&competencia=\\d{4}-\\d{2}&conta=${ACCOUNT}$`)))
  })

  it('consolidado ("todas") é restaurado e não vira a conta principal', async () => {
    mockApi(); open('/agenda?competencia=2026-09&conta=todas')
    render(<PersonalFinance />)
    await screen.findByText('Setembro de 2026')
    await waitFor(() => expect((screen.getByLabelText('Conta') as HTMLSelectElement).value).toBe(''))
    expect(path()).toBe('/agenda?competencia=2026-09&conta=todas')
  })

  it('parâmetros inválidos são substituídos (sem nova entrada) e o ajuste é avisado no bloco de filtros', async () => {
    mockApi(); open('/agenda?competencia=2026-13&tipo=Transfer')
    const before = window.history.length
    render(<PersonalFinance />)
    expect(await screen.findByText(/Parte do link não era válida/)).toBeTruthy()
    expect((screen.getByLabelText('Tipo') as HTMLSelectElement).value).toBe('')
    // A URL é normalizada por replace depois do aviso aparecer: espera o ajuste em vez de assumir a ordem.
    await waitFor(() => { expect(path()).not.toContain('tipo='); expect(path()).not.toContain('2026-13') })
    expect(window.history.length).toBe(before)
  })

  it('conta indisponível volta ao padrão e informa, sem consultar dados com a conta inválida', async () => {
    const calls = mockApi([]); open(`/planejamento?aba=seis-meses&competencia=2026-11&conta=${ACCOUNT}&recuperacao=1`)
    render(<PersonalFinance />)
    expect(await screen.findByText(/A conta do link não está disponível/)).toBeTruthy()
    expect(path()).not.toContain('conta=')
    expect(path()).not.toContain('recuperacao=')
    expect(calls.some(url => url.includes(ACCOUNT) && url.includes('monthly-plan'))).toBe(false)
  })

  it('recuperação: aba, competência e conta do link são restauradas e continuam na URL', async () => {
    mockApi(); open(`/planejamento?aba=seis-meses&competencia=2026-11&conta=${ACCOUNT}&recuperacao=1`)
    render(<PersonalFinance />)
    await waitFor(() => expect(screen.getByRole('tab', { name: /Projeção financeira/ }).getAttribute('aria-selected')).toBe('true'))
    expect((screen.getByLabelText('Competência inicial') as HTMLInputElement).value).toBe('2026-11')
    expect(path()).toBe(`/planejamento?aba=projecao&competencia=2026-11&conta=${ACCOUNT}&recuperacao=1`)
  })

  it('menu por pergunta: abas do Planejamento abrem pelo destino, mantêm o recorte e o endereço antigo continua valendo', async () => {
    mockApi(); open(`/planejamento?aba=seis-meses&competencia=2026-11&conta=${ACCOUNT}`)
    render(<PersonalFinance />)
    await waitFor(() => expect(screen.getByRole('tab', { name: /Projeção financeira/ }).getAttribute('aria-selected')).toBe('true'))
    expect(screen.getByRole('button', { name: 'Área Futuro' }).getAttribute('aria-current')).toBe('location')
    fireEvent.click(screen.getByRole('button', { name: /Cenários/ }))
    await waitFor(() => expect(screen.getByRole('tab', { name: /Cenários/ }).getAttribute('aria-selected')).toBe('true'))
    expect(path()).toBe(`/planejamento?aba=cenarios&competencia=2026-11&conta=${ACCOUNT}`)
    expect(screen.getByRole('heading', { level: 1, name: 'Cenários' })).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Área Ajustes' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Configurações' }))
    fireEvent.click(await screen.findByRole('tab', { name: 'Dias úteis' }))
    await waitFor(() => expect(path()).toMatch(/^\/configuracoes\?aba=dias-uteis&competencia=\d{4}-\d{2}$/))
    expect(screen.getByRole('button', { name: 'Área Ajustes' }).getAttribute('aria-current')).toBe('location')
  })

  it.each([['Planejamento', '/planejamento?aba=projecao&competencia=2026-11', '.planning-hub'], ['Agenda', '/agenda?competencia=2026-11', '.financial-calendar']])('clicar no menu no instante em que a tela aparece não perde o clique (%s)', async (_name, url, selector) => {
    mockApi(); open(url)
    let clicked = false
    // Roda logo depois de a tela entrar no documento, antes dos efeitos que o React deixa para depois da pintura.
    const observer = new MutationObserver(() => {
      if (clicked || !document.querySelector(selector)) return
      clicked = true
      ;[...document.querySelectorAll<HTMLButtonElement>('.app-sidebar button')].find(button => button.textContent?.trim() === 'Objetivos')!.click()
    })
    observer.observe(document.body, { childList: true, subtree: true })
    render(<PersonalFinance />)
    await waitFor(() => expect(clicked).toBe(true))
    observer.disconnect()
    expect(await screen.findByRole('heading', { level: 1, name: 'Objetivos' })).toBeTruthy()
    expect(path()).toMatch(/^\/objetivos/)
  })

  it('Compromissos: o endereço antigo abre a aba certa sem aviso, as abas trocam a tela e o foco, e há um só botão principal (FINUX-57)', async () => {
    mockApi(); open('/previsoes')
    const before = window.history.length
    render(<PersonalFinance />)
    expect(await screen.findByRole('heading', { level: 1, name: 'Previsões' })).toBeTruthy()
    // A URL antiga é trocada por replace depois de a tela aparecer: espera o ajuste em vez de assumir a ordem.
    await waitFor(() => expect(path()).toBe('/compromissos?aba=previsoes'))
    expect(window.history.length).toBe(before)
    expect(screen.queryByText(/Parte do link não era válida/)).toBeNull()
    expect(screen.getByRole('tab', { name: 'Previsões' }).getAttribute('aria-selected')).toBe('true')
    await screen.findByText('Nenhuma previsão encontrada.')
    expect(document.querySelectorAll('#finance-content .button--primary')).toHaveLength(1)

    fireEvent.click(screen.getByRole('tab', { name: 'Dívidas' }))
    expect(await screen.findByRole('heading', { level: 1, name: 'Dívidas' })).toBeTruthy()
    expect(path()).toBe('/compromissos?aba=dividas')
    expect(screen.getAllByRole('heading').map(heading => heading.textContent)).not.toContain('Dívidas e Financiamentos')
    expect(document.querySelectorAll('#finance-content .button--primary')).toHaveLength(1)
    expect(screen.getByRole('button', { name: 'Área Compromissos' }).getAttribute('aria-current')).toBe('location')

    const debts = screen.getByRole('tab', { name: 'Dívidas' }); debts.focus()
    fireEvent.keyDown(debts, { key: 'ArrowLeft' })
    expect(await screen.findByRole('heading', { level: 1, name: 'Recorrências' })).toBeTruthy()
    expect(path()).toBe('/compromissos?aba=recorrencias')
    expect(document.activeElement).toBe(screen.getByRole('tab', { name: 'Recorrências' }))
  })

  // FINUX-32: o leitor de tela navega pelos títulos, pela região principal e pelo nome da aba.
  it.each(['/', '/agenda', '/lancamentos', '/transferencias', '/contas', '/cartoes', '/orcamento', '/planejamento?aba=plano-mensal', '/planejamento?aba=projecao', '/planejamento?aba=seis-meses',
    '/planejamento?aba=cenarios', '/planejamento?aba=dias-uteis', '/compromissos?aba=previsoes', '/compromissos?aba=recorrencias', '/compromissos?aba=dividas', '/objetivos', '/categorias', '/configuracoes', '/configuracoes?aba=dias-uteis', '/configuracoes?aba=familia', '/configuracoes?aba=apagar-dados',
  ])('%s tem um h1, não pula níveis de título, uma região principal e nome próprio na aba', async url => {
    mockApi(); open(url); render(<PersonalFinance />)
    const main = await screen.findByRole('main')
    // As telas já estão baixadas; espera as primeiras respostas da API simulada (as que falham mostram o aviso no lugar).
    await waitFor(() => { expect(main.childElementCount).toBeGreaterThan(0); expect(vi.mocked(fetch).mock.calls.length).toBeGreaterThan(1) })
    const headings = screen.getAllByRole('heading').map(heading => ({ level: Number(heading.tagName[1]), text: heading.textContent }))
    expect(headings.filter(heading => heading.level === 1)).toHaveLength(1)
    expect(headings[0].level).toBe(1)
    expect(headings.filter((heading, index) => index > 0 && heading.level > headings[index - 1].level + 1)).toEqual([])
    expect(document.title).toBe(`${headings[0].text} · Saldo360`)
    // Nenhuma tela inteira é região viva: o leitor de tela releria tudo a cada mudança.
    expect([main, ...main.children].filter(element => element.hasAttribute('aria-live') && element.getAttribute('role') !== 'status')).toEqual([])
  })

  it('voltar e avançar restauram a seção e o recorte de cada entrada', async () => {
    mockApi(); render(<PersonalFinance />)
    fireEvent.change(await screen.findByLabelText('Competência'), { target: { value: '2026-08' } })
    await waitFor(() => expect(path()).toBe('/?competencia=2026-08'))
    fireEvent.click(screen.getByRole('button', { name: 'Agenda' }))
    await screen.findByRole('heading', { name: 'Agenda' })
    window.history.back()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Visão Geral' })).toBeTruthy())
    expect((await screen.findByLabelText('Competência') as HTMLInputElement).value).toBe('2026-08')
    expect(screen.getByRole('button', { name: 'Início' }).getAttribute('aria-current')).toBe('page')
    window.history.forward()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Agenda' })).toBeTruthy())
  })

  it('link direto para Lançamentos restaura competência, conta e tipo', async () => {
    mockApi(); open(`/lancamentos?competencia=2026-09&conta=${ACCOUNT}&tipo=Transfer`)
    render(<PersonalFinance />)
    expect(await screen.findByRole('heading', { name: 'Lançamentos', level: 1 })).toBeTruthy()
    expect((await screen.findByLabelText('Competência') as HTMLInputElement).value).toBe('2026-09')
    await waitFor(() => expect((screen.getByLabelText('Conta bancária') as HTMLSelectElement).value).toBe(ACCOUNT))
    expect((screen.getByLabelText('Tipo') as HTMLSelectElement).value).toBe('Transfer')
    expect(path()).toBe(`/lancamentos?competencia=2026-09&conta=${ACCOUNT}&tipo=Transfer`)
    fireEvent.change(screen.getByLabelText('Tipo'), { target: { value: 'Payment' } })
    await waitFor(() => expect(path()).toBe(`/lancamentos?competencia=2026-09&conta=${ACCOUNT}&tipo=Payment`))
  })

  it('O que mudou leva a Lançamentos com o mês, o tipo e a categoria da variação (FINUX-65)', async () => {
    const calls = mockApi(); open('/')
    const inner = globalThis.fetch
    const cause = { code: 'Spread', description: null, previous: null, current: null, previousCount: null, currentCount: null }
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => String(input).includes('/month-changes?')
      ? Response.json({ state: 'Complete', competence: '2026-12', previousCompetence: '2026-11', from: '2026-12-01', through: '2026-12-23', previousFrom: '2026-11-01', previousThrough: '2026-11-23', wholeMonths: false,
        changes: [{ kind: 'Expense', categoryId: 'food', name: 'Alimentação', previous: '100.00', current: '300.00', difference: '200.00', cause }], dateShifts: [], reasons: [] })
      : inner(input, init)))
    render(<PersonalFinance />)
    fireEvent.click(await screen.findByRole('button', { name: 'Ver lançamentos de Alimentação em novembro' }))
    expect(await screen.findByRole('heading', { name: 'Lançamentos', level: 1 })).toBeTruthy()
    expect(path()).toBe('/lancamentos?competencia=2026-11&tipo=Expense')
    await waitFor(() => expect(calls.some(url => url.includes('/financial-entries?') && url.includes('competence=2026-11') && url.includes('categoryId=food') && url.includes('type=Expense'))).toBe(true))
  })

  it('Voltar e Avançar restauram Lançamentos, Contas e os filtros do lançamento', async () => {
    mockApi(); open('/lancamentos?competencia=2026-08&tipo=Expense')
    render(<PersonalFinance />)
    await screen.findByRole('heading', { name: 'Lançamentos', level: 1 })
    fireEvent.click(screen.getByRole('button', { name: 'Área Contas e cartões' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Contas' }))
    expect(await screen.findByRole('heading', { name: 'Contas', level: 1 })).toBeTruthy()
    expect(path()).toBe('/contas')
    window.history.back()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Lançamentos', level: 1 })).toBeTruthy())
    expect((screen.getByLabelText('Competência') as HTMLInputElement).value).toBe('2026-08')
    expect((screen.getByLabelText('Tipo') as HTMLSelectElement).value).toBe('Expense')
    window.history.forward()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Contas', level: 1 })).toBeTruthy())
  })
})
