import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import { PersonalFinance } from './PersonalFinance'
import { preloadScreens } from './screens'

// Cada tela é um arquivo à parte: já baixadas, trocam na hora, como no site depois da abertura. O primeiro carregamento é testado em screenLoading.test.tsx.
beforeAll(preloadScreens, 60_000)

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

describe('Personal finance shell', () => {
  it('re-enters the same server-authorized Personal after logout/remount without persisting a client-selected context', async () => {
    const calls: string[] = []
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input); calls.push(url)
      if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
      if (url === '/api/me/financial-workspace') return Response.json({ id: 'personal-a', ownerUserId: 'a', name: 'Existente', type: 'Personal', isActive: true })
      return new Response('{}', { status: 503 })
    }))
    const first = render(<PersonalFinance />)
    await screen.findByText('Existente', { selector: '.app-sidebar__workspace strong' })
    first.unmount()
    render(<PersonalFinance />)
    await screen.findByText('Existente', { selector: '.app-sidebar__workspace strong' })
    await waitFor(() => expect(calls.filter(url => url.includes('personal-a/financial-dashboard/overview?'))).toHaveLength(2))
    expect(calls.filter(url => url === '/api/me/financial-workspace')).toHaveLength(2)
    expect(calls.some(url => url === '/api/families')).toBe(false)
    expect(screen.getByText('Orçamento pessoal')).toBeTruthy()
  })

  it('does not show or query the old workspace after switching authenticated identity', async () => {
    const calls: string[] = []
    let current = 'a'
    let old!: (value: Response) => void
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input); calls.push(url)
      if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
      if (url === '/api/me/financial-workspace') {
        if (current === 'a') return new Promise<Response>(resolve => { old = resolve })
        return Response.json({ id: 'personal-b', ownerUserId: 'b', name: 'Orçamento B', type: 'Personal', isActive: true })
      }
      return new Response('{}', { status: 503 })
    }))
    const view = render(<PersonalFinance key="issuer|a" />)
    await waitFor(() => expect(old).toBeDefined())
    current = 'b'; view.rerender(<PersonalFinance key="issuer|b" />)
    await screen.findByText('Orçamento B', { selector: '.app-sidebar__workspace strong' })
    old(Response.json({ id: 'personal-a', ownerUserId: 'a', name: 'Orçamento A', type: 'Personal', isActive: true }))
    await waitFor(() => expect(calls.some(url => url.includes('personal-b/financial-dashboard/overview'))).toBe(true))
    expect(screen.queryByText('Orçamento A', { selector: '.app-sidebar__workspace strong' })).toBeNull()
    expect(calls.some(url => url.includes('/personal-a/'))).toBe(false)
  })

  it('keeps the user area available when bootstrap fails', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => String(input) === '/auth/csrf' ? Response.json({ token: 'csrf' }) : new Response('{}', { status: 503 })))
    render(<PersonalFinance userArea={<button>Sair</button>} />)
    await screen.findByRole('alert')
    expect(screen.getByRole('button', { name: 'Sair' })).toBeTruthy()
  })

  it('keeps the Visão Geral filters (competência e conta) across module navigation', async () => {
    const calls: string[] = []
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input); calls.push(url)
      if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
      if (url === '/api/me/financial-workspace') return Response.json({ id: 'personal-a', ownerUserId: 'a', name: 'Personal', type: 'Personal', isActive: true })
      return new Response('{}', { status: 503 })
    }))
    render(<PersonalFinance />)
    const competence = await screen.findByLabelText('Competência')
    fireEvent.change(competence, { target: { value: '2026-11' } })
    fireEvent.change(screen.getByLabelText('Conta ou consolidado'), { target: { value: 'all' } })
    await waitFor(() => expect(calls.some(url => url.includes('/financial-dashboard/overview') && url.includes('competence=2026-11') && url.includes('scope=all'))).toBe(true))
    fireEvent.click(screen.getByRole('button', { name: 'Área Ajustes' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Configurações' }))
    fireEvent.click(screen.getByRole('button', { name: 'Início' }))
    expect((await screen.findByLabelText('Competência') as HTMLInputElement).value).toBe('2026-11')
    expect((screen.getByLabelText('Conta ou consolidado') as HTMLSelectElement).value).toBe('all')
    expect(screen.getAllByLabelText('Competência')).toHaveLength(1)
  })

  it('opens the personal workspace without consulting a family and keeps social UI separate', async () => {
    const calls: string[] = []
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input); calls.push(url)
      if (url === '/auth/csrf') return new Response(JSON.stringify({ token: 'csrf' }))
      if (url === '/api/me/financial-workspace') {
        expect(init?.method ?? 'GET').toBe('GET')
        return new Response(JSON.stringify({ id: 'personal-a', ownerUserId: 'a', name: 'Meu orçamento', type: 'Personal', isActive: true }))
      }
      if (url === '/api/families') return new Response('[]')
      return new Response('{}', { status: 503 })
    }))
    render(<PersonalFinance />)
    await screen.findByText('Meu orçamento', { selector: '.app-sidebar__workspace strong' })
    await waitFor(() => expect(calls.some(url => url.startsWith('/api/financial-workspaces/personal-a/'))).toBe(true))
    expect(calls).not.toContain('/auth/csrf') // abrir um orçamento que já existe é só leitura
    expect(calls.some(url => url.startsWith('/api/families'))).toBe(false)
    expect(screen.queryByText('Shared')).toBeNull()
    expect(screen.queryByRole('button', { name: 'Família (social)' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Área Ajustes' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Configurações' }))
    expect(calls.some(url => url.startsWith('/api/families'))).toBe(false)
    fireEvent.click(screen.getByRole('tab', { name: 'Família e avisos' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Gerenciar famílias e integrantes' }))
    await screen.findByText('Vínculos familiares não compartilham seu orçamento pessoal.')
    await waitFor(() => expect(calls).toContain('/api/families'))
    expect(calls.some(url => /\/api\/families\/[^/]+\/(accounts|financial-dashboard)/.test(url))).toBe(false)
  })

  it.each([
    ['primeiro acesso', async () => new Response(null, { status: 204 })],
    ['API anterior, sem a leitura', async () => new Response(null, { status: 405 })],
    ['falha de rede na leitura', async () => { throw new TypeError('Failed to fetch') }],
  ])('creates the personal workspace by POST with the CSRF token: %s', async (_case, read) => {
    const posts: RequestInit[] = []
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url === '/auth/csrf') return Response.json({ token: 'csrf-1' })
      if (url !== '/api/me/financial-workspace') return new Response('{}', { status: 503 })
      if (init?.method !== 'POST') return read()
      posts.push(init)
      return Response.json({ id: 'personal-a', ownerUserId: 'a', name: 'Orçamento novo', type: 'Personal', isActive: true })
    }))
    render(<PersonalFinance />)
    await screen.findByText('Orçamento novo', { selector: '.app-sidebar__workspace strong' })
    expect(posts).toHaveLength(1)
    expect((posts[0].headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('csrf-1')
  })

  it('does not create a workspace when the read says it is inactive', async () => {
    const methods: string[] = []
    vi.stubGlobal('fetch', vi.fn(async (_input: RequestInfo | URL, init?: RequestInit) => { methods.push(init?.method ?? 'GET'); return new Response('{}', { status: 409 }) }))
    render(<PersonalFinance />)
    expect((await screen.findByRole('alert')).textContent).toContain('HTTP 409')
    expect(methods).toEqual(['GET'])
  })

  it('does not mount financial data when ensure fails', async () => {
    const calls: string[] = []
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input); calls.push(url)
      return url === '/auth/csrf' ? new Response(JSON.stringify({ token: 'csrf' })) : new Response('{}', { status: 409 })
    }))
    render(<PersonalFinance />)
    await screen.findByRole('alert')
    expect(calls.some(url => url.startsWith('/api/financial-workspaces/'))).toBe(false)
    expect(screen.queryByRole('button', { name: 'Contas' })).toBeNull()
  })
})
