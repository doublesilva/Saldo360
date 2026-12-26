import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Integration, IntegrationList } from '../api/integrations'
import { IntegrationSettings } from './IntegrationSettings'
import { WorkspaceSettings } from './WorkspaceSettings'

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

const SECRET = '111111:segredo-de-teste'
const empty: Integration = { key: 'telegram', name: 'Telegram', description: 'Um bot envia o aviso.', state: 'NotConfigured', accountLabel: null, updatedAt: null,
  fields: [{ key: 'botToken', label: 'Credencial do bot', help: 'Crie um bot e cole a credencial.', secret: true }] }
const configured: Integration = { ...empty, state: 'Configured', accountLabel: 'primeiro_bot', updatedAt: '2026-12-26T15:00:00Z' }
const problem = (status: number, body: object) => new Response(JSON.stringify({ status, ...body }), { status })

function api(item: Integration, answers: Record<string, () => Response> = {}, over: { vaultReady?: boolean; access?: () => Response } = {}) {
  const server = { list: { vaultReady: over.vaultReady ?? true, items: [item] } as IntegrationList, calls: [] as { method: string; url: string; body: unknown }[], reads: [] as string[] }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input), method = init?.method ?? 'GET'
    if (url === '/auth/csrf') return new Response(JSON.stringify({ token: 'csrf' }))
    if (method === 'GET') server.reads.push(url)
    if (url === '/api/integrations/access') return over.access?.() ?? new Response(JSON.stringify({ administrator: true }))
    if (method !== 'GET') { server.calls.push({ method, url, body: init?.body ? JSON.parse(String(init.body)) : null }); return answers[method]() }
    return url === '/api/integrations' ? new Response(JSON.stringify(server.list)) : problem(404, {})
  }))
  return server
}
const ok = (item: Integration) => () => new Response(JSON.stringify(item))
const input = () => screen.getByLabelText('Credencial do bot') as HTMLInputElement
const type = (value: string) => fireEvent.change(input(), { target: { value } })

describe('Integrações', () => {
  it('confere e salva a credencial, que some da tela; fica só a conta e a data', async () => {
    const server = api(empty, { PUT: ok(configured) })
    const { container } = render(<IntegrationSettings />)
    fireEvent.click(await screen.findByRole('button', { name: 'Informar credencial' }))
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'Informar credencial' }))
    expect([input().type, input().autocomplete]).toEqual(['password', 'off'])
    fireEvent.click(screen.getByRole('button', { name: 'Conferir e salvar' }))
    expect(screen.getByRole('alert').textContent).toBe('Informe: Credencial do bot.')
    expect(server.calls).toEqual([])

    type(SECRET)
    fireEvent.click(screen.getByRole('button', { name: 'Conferir e salvar' }))
    expect(await screen.findByText('Credencial conferida e salva. Conta em uso: primeiro_bot.')).toBeTruthy()
    expect(server.calls).toEqual([{ method: 'PUT', url: '/api/integrations/telegram/credential', body: { values: { botToken: SECRET } } }])
    expect(screen.getByText('Credencial salva em 26/12/2026 às 12:00')).toBeTruthy()
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'Telegram' }))
    expect(container.innerHTML).not.toContain('segredo')
    fireEvent.click(screen.getByRole('button', { name: 'Trocar credencial' }))
    expect(input().value).toBe('') // nunca reaparece
    expect(screen.getByText(/precisará vincular de novo/)).toBeTruthy()
  })

  it('recusada fica no campo; fora do ar explica sem pedir para atualizar, e a conta atual continua', async () => {
    let answer = () => problem(400, { errors: { botToken: ['O Telegram não reconheceu essa credencial.'] } })
    api(configured, { PUT: () => answer() })
    render(<IntegrationSettings />)
    fireEvent.click(await screen.findByRole('button', { name: 'Trocar credencial' }))
    type(SECRET)
    fireEvent.click(screen.getByRole('button', { name: 'Conferir e salvar' }))
    expect((await screen.findByRole('alert')).textContent).toBe('O Telegram não reconheceu essa credencial.')
    expect(input().getAttribute('aria-invalid')).toBe('true')
    answer = () => problem(409, { code: 'INTEGRATION_UNREACHABLE', detail: 'Nada foi alterado; tente de novo em instantes.' })
    fireEvent.click(screen.getByRole('button', { name: 'Conferir e salvar' }))
    await waitFor(() => expect(screen.getByRole('alert').textContent).toBe('Nada foi alterado; tente de novo em instantes.'))
    expect(input().value).toBe(SECRET) // dá para tentar de novo sem colar outra vez
    expect(screen.getByText('primeiro_bot')).toBeTruthy()
  })

  it('testar não envia nada, e remover só depois de confirmar', async () => {
    const server = api(configured, { POST: ok(configured), DELETE: ok({ ...empty, updatedAt: configured.updatedAt }) })
    render(<IntegrationSettings />)
    fireEvent.click(await screen.findByRole('button', { name: 'Testar' }))
    expect(await screen.findByText(/Funcionando: a credencial de primeiro_bot/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Remover' }))
    expect(screen.getByText(/para de funcionar para todos na hora/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Cancelar' }))
    expect(server.calls.map(call => call.method)).toEqual(['POST'])
    fireEvent.click(screen.getByRole('button', { name: 'Remover' }))
    fireEvent.click(screen.getByRole('button', { name: 'Remover credencial' }))
    expect(await screen.findByText('Credencial removida.')).toBeTruthy()
    expect(screen.getByText('Não configurada')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Testar' })).toBeNull()
  })

  it('sem a chave do servidor explica e não oferece o campo; com outra chave pede a credencial de novo', async () => {
    api(empty, {}, { vaultReady: false })
    const view = render(<IntegrationSettings />)
    expect(await screen.findByText(/Falta a chave de proteção no servidor/)).toBeTruthy()
    expect(screen.queryByRole('button')).toBeNull()
    view.unmount()
    api({ ...configured, state: 'Unreadable' })
    render(<IntegrationSettings />)
    expect(await screen.findByText('Informe de novo')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Testar' })).toBeNull()
    expect(screen.getByRole('button', { name: 'Trocar credencial' })).toBeTruthy()
  })
})

describe('A aba Integrações', () => {
  const open = (tab: 'family' | 'integrations') => render(<WorkspaceSettings workspaceId="w" tab={tab} competence="2026-12" onSelect={vi.fn()} onNavigate={vi.fn()} onReset={vi.fn()} />)
  const names = () => screen.getAllByRole('tab').map(tab => tab.textContent)

  it('aparece para o administrador, antes de "Apagar dados"', async () => {
    api(configured)
    open('integrations')
    expect(await screen.findByText('primeiro_bot')).toBeTruthy()
    expect(names()).toEqual(['Cálculo', 'Dias úteis', 'Família e avisos', 'Integrações', 'Apagar dados'])
  })

  it('não existe para os demais: o link direto abre a primeira aba e nada é consultado', async () => {
    const server = api(configured, {}, { access: () => new Response(JSON.stringify({ administrator: false })) })
    open('integrations')
    await waitFor(() => expect(screen.getByRole('tab', { name: 'Cálculo' }).getAttribute('aria-selected')).toBe('true'))
    expect(names()).not.toContain('Integrações')
    expect(server.reads).not.toContain('/api/integrations')
  })

  it('falha ao conferir o acesso não vira recusa: no link direto dá para tentar de novo', async () => {
    let fail = true
    api(configured, {}, { access: () => fail ? problem(500, {}) : new Response(JSON.stringify({ administrator: true })) })
    open('integrations')
    const retry = await screen.findByRole('button', { name: 'Tentar novamente' })
    fail = false
    fireEvent.click(retry)
    expect(await screen.findByText('primeiro_bot')).toBeTruthy()
  })
})
