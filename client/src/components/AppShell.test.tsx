import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { AppShell } from './AppShell'
import { sectionPaths, type RouteSection } from '../routing'

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

it('provides contextual information on every route and closes it on navigation or Escape', () => {
  const routes = Object.keys(sectionPaths) as RouteSection[]
  const screenFor = (section: RouteSection) => <AppShell section={section} onNavigate={vi.fn()} workspaceName="Personal" automation>Conteúdo</AppShell>
  const view = render(screenFor(routes[0]))
  const descriptions = new Set<string>()
  for (const section of routes) {
    view.rerender(screenFor(section))
    const heading = screen.getByRole('heading', { level: 1 })
    const info = heading.parentElement!.querySelector('details')!
    const trigger = info.querySelector('summary')!
    expect(trigger.getAttribute('aria-label')).toBe(`Informações sobre ${heading.textContent}`)
    expect(info.open).toBe(false)
    fireEvent.click(trigger)
    expect(info.open).toBe(true)
    const description = info.querySelector('p')!.textContent!
    expect(description.trim().length).toBeGreaterThan(0)
    descriptions.add(description)
  }
  expect(descriptions.size).toBe(routes.length)
  const openInfo = view.container.querySelector<HTMLDetailsElement>('.page-info[open]')!
  fireEvent.keyDown(openInfo.querySelector('summary')!, { key: 'Escape' })
  expect(openInfo.open).toBe(false)
})

const destinations = (nav: HTMLElement) => Array.from(nav.querySelectorAll<HTMLButtonElement>('.app-sidebar__items > button')).map(button => button.textContent)

function useMobileViewport() {
  let resize: (() => void) | undefined
  const viewport = { matches: true, addEventListener: (_: string, callback: () => void) => { resize = callback }, removeEventListener: vi.fn() }
  vi.stubGlobal('matchMedia', vi.fn(() => viewport))
  return { viewport, resize: () => resize?.() }
}

const destinationNames = (nav: HTMLElement) => Array.from(nav.querySelectorAll('.app-sidebar__group-toggle span:first-child')).map(group => group.textContent)

it('organiza o menu em nove destinos por pergunta e abre só o destino atual', () => {
  const navigate = vi.fn()
  render(<AppShell section="cards" onNavigate={navigate} workspaceName="Meu orçamento" userArea={<button>Sair</button>} controls={<label>Competência<input type="month" /></label>}><p>Conteúdo atual</p></AppShell>)
  const nav = screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })
  expect(destinationNames(nav)).toEqual(['Início', 'Agenda', 'Lançamentos', 'Contas e cartões', 'Orçamento', 'Compromissos', 'Futuro', 'Objetivos', 'Ajustes'])
  expect(destinations(nav)).toEqual(['Contas', 'Cartões'])
  expect(within(nav).getByRole('button', { name: 'Área Contas e cartões' }).getAttribute('aria-current')).toBe('location')
  expect(within(nav).getByRole('button', { name: /Cartões$/ }).getAttribute('aria-current')).toBe('page')
  expect(screen.getByRole('heading', { name: 'Cartões' })).toBeTruthy()
  expect(screen.getByRole('button', { name: 'Sair' })).toBeTruthy()
  expect(screen.getByLabelText('Competência')).toBeTruthy()
  expect(screen.getByText('Conteúdo atual').closest('#finance-content')?.classList.contains('internal-page')).toBe(true)
  // Destino de uma tela leva direto a ela; os demais abrem a lista sem navegar.
  fireEvent.click(within(nav).getByRole('button', { name: 'Agenda' }))
  expect(navigate).toHaveBeenLastCalledWith('calendar')
  fireEvent.click(within(nav).getByRole('button', { name: 'Área Futuro' }))
  expect(navigate).toHaveBeenCalledTimes(1)
  expect(destinations(nav)).toEqual(['Projeção', 'Seis meses', 'Cenários'])
  fireEvent.click(within(nav).getByRole('button', { name: /Projeção/ }))
  expect(navigate).toHaveBeenLastCalledWith('planning:projection')
  expect(within(nav).queryByRole('button', { name: /Relatórios/ })).toBeNull()
})

it('nenhuma tela fica sem acesso: toda seção e toda aba do Planejamento têm um item no menu', () => {
  render(<AppShell section="overview" onNavigate={vi.fn()} workspaceName="Personal" automation>Body</AppShell>)
  const nav = screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })
  const reachable: string[] = ['Início', 'Agenda', 'Objetivos']
  for (const toggle of within(nav).getAllByRole('button', { name: /^Área / })) {
    fireEvent.click(toggle)
    reachable.push(...destinations(nav).map(label => label ?? ''))
  }
  expect(reachable.sort()).toEqual(['Agenda', 'Automação', 'Cartões', 'Categorias', 'Cenários', 'Configurações', 'Contas', 'Dias úteis', 'Dívidas', 'Início', 'Lançamentos', 'Objetivos', 'Orçamento',
    'Plano mensal', 'Previsões', 'Projeção', 'Recorrências', 'Seis meses', 'Transferências'])
})

it('mostra a aba do Planejamento no destino a que pertence', () => {
  const view = render(<AppShell section="planning" planningTab="six" onNavigate={vi.fn()} workspaceName="Personal">Body</AppShell>)
  const nav = () => screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })
  expect(screen.getByRole('heading', { level: 1, name: 'Seis meses' })).toBeTruthy()
  expect(screen.getByText(/Detalhe de seis meses/)).toBeTruthy() // a ajuda fala da aba aberta, não do plano mensal
  expect(within(nav()).getByRole('button', { name: 'Área Futuro' }).getAttribute('aria-current')).toBe('location')
  expect(within(nav()).getByRole('button', { name: /Seis meses/ }).getAttribute('aria-current')).toBe('page')
  view.rerender(<AppShell section="planning" onNavigate={vi.fn()} workspaceName="Personal">Body</AppShell>)
  expect(within(nav()).getByRole('button', { name: 'Área Orçamento' }).getAttribute('aria-current')).toBe('location')
  expect(within(nav()).getByRole('button', { name: /Plano mensal/ }).getAttribute('aria-current')).toBe('page')
  view.rerender(<AppShell section="planning" planningTab="calendar" onNavigate={vi.fn()} workspaceName="Personal">Body</AppShell>)
  expect(within(nav()).getByRole('button', { name: 'Área Ajustes' }).getAttribute('aria-current')).toBe('location')
  expect(screen.getByRole('heading', { level: 1, name: 'Dias úteis' })).toBeTruthy()
})

it('shows Automação under Ajustes only when the integration is enabled', () => {
  const navigate = vi.fn()
  const view = render(<AppShell section="automation" onNavigate={navigate} workspaceName="Meu orçamento" automation><p>Conteúdo</p></AppShell>)
  const nav = screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })
  expect(destinations(nav)).toEqual(['Categorias', 'Dias úteis', 'Configurações', 'Automação'])
  expect(within(nav).getByRole('button', { name: 'Área Ajustes' }).getAttribute('aria-current')).toBe('location')
  expect(within(nav).getByRole('button', { name: /Automação/ }).getAttribute('aria-current')).toBe('page')
  expect(within(nav).queryByText(/Laborat/)).toBeNull()
  fireEvent.click(within(nav).getByRole('button', { name: /Automação/ }))
  expect(navigate).toHaveBeenCalledWith('automation')
  view.rerender(<AppShell section="overview" onNavigate={navigate} workspaceName="Meu orçamento"><p>Conteúdo</p></AppShell>)
  expect(within(screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })).queryByRole('button', { name: /Automação/ })).toBeNull()
})

it('opens the mobile menu, confines focus, closes on Escape and restores focus', async () => {
  useMobileViewport()
  render(<AppShell section="overview" onNavigate={vi.fn()} workspaceName="Personal"><p>Conteúdo</p></AppShell>)
  const trigger = screen.getByRole('button', { name: 'Abrir menu lateral' })
  fireEvent.click(trigger)
  expect(trigger.getAttribute('aria-expanded')).toBe('true')
  expect(document.body.style.overflow).toBe('hidden')
  const nav = screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })
  await waitFor(() => expect(document.activeElement).toBe(within(nav).getByRole('button', { name: 'Início' })))
  const close = screen.getByRole('button', { name: 'Fechar navegação' })
  close.focus(); fireEvent.keyDown(close, { key: 'Tab', shiftKey: true })
  expect(document.activeElement).toBe(within(nav).getByRole('button', { name: 'Área Ajustes' }))
  fireEvent.keyDown(document.activeElement!, { key: 'Escape' })
  expect(trigger.getAttribute('aria-expanded')).toBe('false')
  await waitFor(() => expect(document.activeElement).toBe(trigger))
  expect(document.body.style.overflow).toBe('')
})

it('expands mobile groups without navigating and reopens the current group', async () => {
  useMobileViewport()
  const navigate = vi.fn()
  const view = render(<AppShell section="cards" onNavigate={navigate} workspaceName="Personal">Body</AppShell>)
  const trigger = screen.getByRole('button', { name: 'Abrir menu lateral' })
  fireEvent.click(trigger)
  const nav = screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })
  expect(destinations(nav)).toEqual(['Contas', 'Cartões'])
  fireEvent.click(within(nav).getByRole('button', { name: 'Área Compromissos' }))
  expect(navigate).not.toHaveBeenCalled()
  expect(destinations(nav)).toEqual(['Previsões', 'Recorrências', 'Dívidas'])
  fireEvent.click(within(nav).getByRole('button', { name: /Previsões/ }))
  expect(navigate).toHaveBeenCalledWith('planned')
  view.rerender(<AppShell section="calendar" onNavigate={navigate} workspaceName="Personal">Body</AppShell>)
  expect(trigger.getAttribute('aria-expanded')).toBe('false')
  await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { level: 1, name: 'Agenda' })))
  fireEvent.click(trigger)
  const reopened = screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })
  expect(within(reopened).getByRole('button', { name: 'Agenda' }).getAttribute('aria-current')).toBe('page')
  expect(destinations(reopened)).toEqual([])
})

it('closes the drawer when returning to a desktop viewport', async () => {
  const { viewport, resize } = useMobileViewport()
  render(<AppShell section="overview" onNavigate={vi.fn()} workspaceName="Personal">Body</AppShell>)
  const trigger = screen.getByRole('button', { name: 'Abrir menu lateral' })
  fireEvent.click(trigger)
  act(() => { viewport.matches = false; resize() })
  await waitFor(() => expect(trigger.getAttribute('aria-expanded')).toBe('false'))
  expect(document.body.style.overflow).toBe('')
})

it('does not offer retired flows', () => {
  render(<AppShell section="overview" onNavigate={vi.fn()} workspaceName="Personal">Body</AppShell>)
  const labels = destinations(screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' })).map(label => label ?? '')
  for (const retired of [/Documentos/i, /Inbox/i, /E-?mail/i, /Importa/i, /Concilia/i, /Confer/i]) expect(labels.filter(label => retired.test(label))).toEqual([])
})

it('focuses the title on direct navigation', () => {
  render(<AppShell section="calendar" onNavigate={vi.fn()} workspaceName="Meu orçamento"><p>Conteúdo</p></AppShell>)
  expect(document.activeElement).toBe(screen.getByRole('heading', { level: 1, name: 'Agenda' }))
})

it('no celular leva o usuário e o Sair para o menu e mantém a barra inferior com ícone e nome', () => {
  useMobileViewport()
  const navigate = vi.fn()
  const view = render(<AppShell section="overview" onNavigate={navigate} workspaceName="Personal" userArea={<button>Sair</button>}>Body</AppShell>)
  expect(view.container.querySelector('.app-topbar')!.textContent).not.toContain('Sair')
  const bar = screen.getByRole('navigation', { name: 'Atalhos da navegação' })
  expect(within(bar).getAllByRole('button').map(button => button.textContent)).toEqual(['Início', 'Agenda', 'Lançamentos', 'Orçamento', 'Mais'])
  expect(bar.querySelectorAll('svg[aria-hidden="true"]')).toHaveLength(5)
  expect(within(bar).getByRole('button', { name: 'Início' }).getAttribute('aria-current')).toBe('location')
  fireEvent.click(within(bar).getByRole('button', { name: 'Lançamentos' }))
  expect(navigate).toHaveBeenLastCalledWith('transactions')
  fireEvent.click(within(bar).getByRole('button', { name: 'Orçamento' }))
  expect(navigate).toHaveBeenLastCalledWith('budgets')
  fireEvent.click(within(bar).getByRole('button', { name: 'Mais' }))
  expect(within(screen.getByRole('dialog', { name: 'Menu lateral' })).getByRole('button', { name: 'Sair' })).toBeTruthy()
})

it('na barra inferior, "Mais" fica marcado nos destinos sem atalho e abre o menu no destino atual', () => {
  useMobileViewport()
  render(<AppShell section="planning" planningTab="projection" onNavigate={vi.fn()} workspaceName="Personal">Body</AppShell>)
  const bar = screen.getByRole('navigation', { name: 'Atalhos da navegação' })
  expect(within(bar).getAllByRole('button').filter(button => button.getAttribute('aria-current') === 'location').map(button => button.textContent)).toEqual(['Mais'])
  fireEvent.click(within(bar).getByRole('button', { name: 'Mais' }))
  expect(destinations(screen.getByRole('navigation', { name: 'Navegação do orçamento pessoal' }))).toEqual(['Projeção', 'Seis meses', 'Cenários'])
})

it('na barra inferior, Transferências marca o atalho Lançamentos e o plano mensal marca Orçamento', () => {
  useMobileViewport()
  const view = render(<AppShell section="transfers" onNavigate={vi.fn()} workspaceName="Personal">Body</AppShell>)
  const current = () => within(screen.getByRole('navigation', { name: 'Atalhos da navegação' })).getAllByRole('button').filter(button => button.getAttribute('aria-current') === 'location').map(button => button.textContent)
  expect(current()).toEqual(['Lançamentos'])
  view.rerender(<AppShell section="planning" onNavigate={vi.fn()} workspaceName="Personal">Body</AppShell>)
  expect(current()).toEqual(['Orçamento'])
})
