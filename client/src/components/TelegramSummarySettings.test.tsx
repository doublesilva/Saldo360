import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import type { TelegramSummary } from '../api/telegramSummary'
import { TelegramSummarySettings } from './TelegramSummarySettings'

afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.useRealTimers() })

const base: TelegramSummary = {
  available: true, status: null, schedule: null, expiresAt: null, consentedAt: null, nextRunAt: null, revokedReason: null, lastDelivery: null, contentVersion: 1, values: null,
  preview: 'Seu resumo do Saldo360 está disponível.',
}
const schedule = { frequency: 'Weekly' as const, weekday: 1, dayOfMonth: null, time: '08:00' }
const active: TelegramSummary = { ...base, status: 'Active', schedule, consentedAt: '2026-12-22T15:00:00Z', nextRunAt: '2026-12-28T11:00:00Z' }

function api(initial: TelegramSummary, answers: Record<string, () => Response> = {}) {
  const server = { state: initial, calls: [] as { method: string; url: string; body: unknown }[] }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input), method = init?.method ?? 'GET'
    if (url === '/auth/csrf') return new Response(JSON.stringify({ token: 'csrf' }))
    if (method !== 'GET') server.calls.push({ method, url, body: init?.body ? JSON.parse(String(init.body)) : null })
    const answer = answers[`${method} ${url.split('telegram-summary')[1]}`]
    return answer ? answer() : new Response(JSON.stringify(server.state))
  }))
  return server
}

it('leva do horário ao código e só ativa com o consentimento marcado', async () => {
  const server = api(base, {
    'POST /link': () => { server.state = { ...base, status: 'AwaitingChat', schedule }; return new Response(JSON.stringify({ url: 'https://t.me/bot?start=x', expiresAt: '2026-12-22T15:10:00Z' })) },
    'POST /approve': () => { server.state = active; return new Response(JSON.stringify(active)) },
  })
  render(<TelegramSummarySettings workspaceId="w" />)
  fireEvent.click(await screen.findByRole('button', { name: 'Vincular Telegram' }))
  const link = await screen.findByRole('link', { name: 'Abrir o Telegram' })
  expect(link.getAttribute('href')).toBe('https://t.me/bot?start=x')
  expect(server.calls[0].body).toEqual(schedule)

  server.state = { ...base, status: 'AwaitingApproval', schedule } // a conversa abriu o link
  const code = await screen.findByLabelText('Código do Telegram', {}, { timeout: 5000 })
  await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'Confirme o vínculo' })))
  expect(screen.getByText(base.preview)).toBeTruthy()
  const activate = screen.getByRole('button', { name: 'Ativar aviso' }) as HTMLButtonElement
  fireEvent.change(code, { target: { value: '12 34 56' } })
  expect(activate.disabled).toBe(true)
  fireEvent.click(screen.getByRole('checkbox'))
  fireEvent.click(activate)
  expect(await screen.findByText(/Próximo aviso: 28\/12\/2026 às 08:00/)).toBeTruthy()
  expect(server.calls.at(-1)?.body).toEqual({ code: '123456', consentVersion: 1 })
}, 10_000)

it('mostra o código errado sem perder o formulário', async () => {
  api({ ...base, status: 'AwaitingApproval', schedule }, { 'POST /approve': () => new Response(JSON.stringify({ errors: { code: ['Código incorreto.'] } }), { status: 400 }) })
  render(<TelegramSummarySettings workspaceId="w" />)
  fireEvent.change(await screen.findByLabelText('Código do Telegram'), { target: { value: '111111' } })
  fireEvent.click(screen.getByRole('checkbox'))
  fireEvent.click(screen.getByRole('button', { name: 'Ativar aviso' }))
  expect((await screen.findByRole('alert')).textContent).toContain('Código incorreto.')
  expect(screen.getByLabelText('Código do Telegram')).toBeTruthy()
})

it('cancela com um clique e muda o horário', async () => {
  const server = api(active, {
    'PUT /schedule': () => new Response(JSON.stringify({ ...active, schedule: { ...schedule, frequency: 'Monthly', weekday: null, dayOfMonth: 5 } })),
    'DELETE ': () => new Response(JSON.stringify({ ...base, status: 'Revoked', schedule, revokedReason: 'User' })),
  })
  render(<TelegramSummarySettings workspaceId="w" />)
  fireEvent.click(await screen.findByRole('button', { name: 'Mudar o horário' }))
  fireEvent.change(screen.getByLabelText('Frequência'), { target: { value: 'Monthly' } })
  fireEvent.change(screen.getByLabelText('Dia do mês'), { target: { value: '5' } })
  fireEvent.click(screen.getByRole('button', { name: 'Salvar horário' }))
  expect(await screen.findByText(/todo mês, no dia 5, às 08:00/)).toBeTruthy()
  expect(server.calls[0].body).toEqual({ frequency: 'Monthly', weekday: null, dayOfMonth: 5, time: '08:00' })
  fireEvent.click(screen.getByRole('button', { name: 'Cancelar aviso' }))
  expect(await screen.findByText(/Nenhuma mensagem será enviada/)).toBeTruthy()
})

it('envia agora, acompanha até sair e mostra a recusa', async () => {
  const delivery = { dueAt: '2026-12-22T16:00:00Z', diagnostic: null, withValues: true }
  let refuse = false
  const server = api(active, {
    'POST /send': () => {
      if (refuse) return new Response(JSON.stringify({ status: 409, detail: 'Um aviso acabou de sair.' }), { status: 409 })
      server.state = { ...active, lastDelivery: { ...delivery, status: 'Sent' } }
      return new Response(JSON.stringify({ ...active, lastDelivery: { ...delivery, status: 'Pending', withValues: false } }))
    },
  })
  render(<TelegramSummarySettings workspaceId="w" />)
  fireEvent.click(await screen.findByRole('button', { name: 'Enviar agora' }))
  expect(await screen.findByText(/22\/12\/2026 às 13:00: na fila, sai em instantes/)).toBeTruthy()
  expect((screen.getByRole('button', { name: 'Enviar agora' }) as HTMLButtonElement).disabled).toBe(true)
  expect(await screen.findByText(/enviado, com o resumo/, {}, { timeout: 5000 })).toBeTruthy()
  expect(server.calls).toHaveLength(1)
  refuse = true
  fireEvent.click(screen.getByRole('button', { name: 'Enviar agora' }))
  expect((await screen.findByRole('alert')).textContent).toContain('Um aviso acabou de sair.')
}, 10_000)

it('some sem o bot no servidor, mas deixa cancelar um aviso ativo', async () => {
  api({ ...base, available: false })
  const { container, unmount } = render(<TelegramSummarySettings workspaceId="w" />)
  await waitFor(() => expect(container.innerHTML).toBe(''))
  unmount()
  api({ ...active, available: false })
  render(<TelegramSummarySettings workspaceId="w" />)
  expect(await screen.findByRole('button', { name: 'Cancelar aviso' })).toBeTruthy()
  expect(screen.getByText(/envio está desligado/)).toBeTruthy()
  expect(screen.queryByRole('button', { name: 'Enviar agora' })).toBeNull()
  await act(async () => {})
})

it('só inclui valores depois da prévia e do consentimento próprio', async () => {
  const allowed: TelegramSummary = { ...active, values: { indicators: ['FinancialHealth', 'Attention'], consentedAt: '2026-12-22T15:00:00Z', paused: false } }
  const preview = () => new Response(JSON.stringify({ text: 'Bom dia, Teste!', accountId: 'conta', version: 2, omitted: [], buttons: ['Ver pendências', 'Abrir Saldo360'] }))
  const server = api(active, {
    'GET /values/preview?indicators=FinancialHealth&indicators=Budget&indicators=MonthClosing&indicators=OverdraftExit&indicators=Attention': preview,
    'GET /values/preview?indicators=FinancialHealth&indicators=Attention': preview,
    'PUT /values': () => new Response(JSON.stringify(allowed)), 'DELETE /values': () => new Response(JSON.stringify(active)),
  })
  render(<TelegramSummarySettings workspaceId="w" />)
  fireEvent.click(await screen.findByRole('button', { name: 'Incluir o resumo' }))
  fireEvent.click(screen.getByRole('button', { name: 'Ver prévia' }))
  expect(await screen.findByText('Botões abaixo da mensagem: Ver pendências e Abrir Saldo360.')).toBeTruthy()
  fireEvent.click(screen.getByLabelText(/Autorizo enviar este resumo/))
  for (const name of ['Orçamento mensal', 'Fechamento projetado', 'Saída do cheque especial']) fireEvent.click(screen.getByLabelText(name))
  expect(screen.queryByText('Bom dia, Teste!')).toBeNull() // outra escolha pede outra prévia
  fireEvent.click(screen.getByRole('button', { name: 'Ver prévia' }))
  expect((await screen.findByRole('button', { name: 'Receber este resumo' }) as HTMLButtonElement).disabled).toBe(true)
  expect(server.calls).toEqual([])
  fireEvent.click(screen.getByLabelText(/Autorizo enviar este resumo/))
  fireEvent.click(screen.getByRole('button', { name: 'Receber este resumo' }))
  expect(await screen.findByText(/saúde financeira, atenção para hoje/)).toBeTruthy()
  expect(server.calls[0].body).toEqual({ indicators: ['FinancialHealth', 'Attention'], accountId: 'conta', consentVersion: 2 })
  fireEvent.click(screen.getByRole('button', { name: 'Parar de enviar o resumo' }))
  expect(await screen.findByText('Hoje a mensagem só avisa que o resumo está disponível.')).toBeTruthy()
})

it('avisa quando os valores estão suspensos', async () => {
  api({ ...active, values: { indicators: [], consentedAt: '2026-12-22T15:00:00Z', paused: true } })
  render(<TelegramSummarySettings workspaceId="w" />)
  expect(await screen.findByText(/O resumo está suspenso/)).toBeTruthy()
  expect(screen.getByRole('button', { name: 'Rever o resumo' })).toBeTruthy()
})
