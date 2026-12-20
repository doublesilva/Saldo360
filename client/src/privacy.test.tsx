import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import { FinancialAmount } from './components/FinancialAmount'
import { PersonalFinance } from './components/PersonalFinance'
import { preloadScreens } from './components/screens'
import { formatBrlDecimal, formatBrlExact, HIDDEN_AMOUNT } from './money'
import { setValuesHidden, useValuesHidden } from './privacy'
import { money } from './pluggyFormat'

// Cada tela é um arquivo à parte: já baixadas, trocam na hora, como no site depois da abertura. O primeiro carregamento é testado em screenLoading.test.tsx.
beforeAll(preloadScreens, 60_000)

const KEY = 'saldo360.hide-values'
afterEach(() => { cleanup(); act(() => setValuesHidden(false)); vi.unstubAllGlobals() })

describe('Ocultar valores', () => {
  it('a máscara é a mesma para qualquer quantia e não revela sinal nem tamanho', () => {
    setValuesHidden(true)
    for (const value of ['0.00', '5.10', '-1300.00', '29999999999999.97']) expect(formatBrlDecimal(value)).toBe(HIDDEN_AMOUNT)
    expect(money('12.5', 'USD')).toBe(HIDDEN_AMOUNT)
    expect(money('12.12345')).toBe(HIDDEN_AMOUNT)
    render(<FinancialAmount value="50.00" signed />)
    expect(screen.getByText(/••••/).textContent).toBe(HIDDEN_AMOUNT)
  })

  it('"Indisponível" e "Não informado" continuam escritos: ausência de dado não é valor oculto', () => {
    setValuesHidden(true)
    render(<FinancialAmount value={null} />)
    expect(screen.getByText('Indisponível')).toBeTruthy()
    expect(money(null)).toBe('Não informado')
    expect(() => formatBrlDecimal('abc')).toThrow()
  })

  it('o formato exato, usado nas perguntas de confirmação, ignora a preferência', () => {
    setValuesHidden(true)
    expect(formatBrlExact('-1300.00').replace(/\s/g, ' ')).toBe('-R$ 1.300,00')
  })

  it('a escolha fica gravada no aparelho, vale já na abertura e acompanha outra aba', async () => {
    setValuesHidden(true)
    expect(window.localStorage.getItem(KEY)).toBe('1')
    vi.resetModules()
    expect((await import('./privacy')).valuesHidden()).toBe(true)
    setValuesHidden(false)
    expect(window.localStorage.getItem(KEY)).toBeNull()
    const Probe = () => <p>{useValuesHidden() ? 'oculto' : 'visível'}</p>
    render(<Probe />)
    window.localStorage.setItem(KEY, '1')
    act(() => { window.dispatchEvent(new StorageEvent('storage', { key: KEY, newValue: '1' })) })
    expect(screen.getByText('oculto')).toBeTruthy()
  })

  it('o botão do cabeçalho troca os valores da tela aberta sem nova consulta; a confirmação mostra a quantia', async () => {
    const calls: string[] = []
    const transfer = {
      id: 't1', transferDate: '2026-10-05', description: 'Reserva', amount: '1234.56', status: 'Active', notes: null, createdAt: '2026-10-05T00:00:00Z', cancelledAt: null,
      sourceAccount: { id: 'a', name: 'Conta A', financialScope: 'PF' }, destinationAccount: { id: 'b', name: 'Conta B', financialScope: 'PF' },
    }
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input); calls.push(url)
      if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
      if (url === '/api/me/financial-workspace') return Response.json({ id: 'w', ownerUserId: 'u', name: 'Teste', type: 'Personal', isActive: true })
      if (url.includes('/transfers')) return Response.json({ items: [transfer], page: 1, pageSize: 20, totalCount: 1 })
      if (url.includes('/accounts')) return Response.json([])
      return new Response('{}', { status: 404 })
    }))
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    window.history.replaceState(null, '', '/transferencias')
    render(<PersonalFinance />)
    await waitFor(() => expect(document.body.textContent).toMatch(/R\$\s1\.234,56/))
    // As transferências planejadas só são consultadas depois que as contas carregam: sem esperar a abertura terminar, a contagem depende da velocidade da máquina.
    await waitFor(() => { for (const path of ['/pluggy-poc/status', '/planned-transfers']) expect(calls.some(url => url.includes(path))).toBe(true) })
    const before = calls.length
    const toggle = within(screen.getByRole('banner')).getByRole('button', { name: 'Ocultar valores' })
    expect(toggle.getAttribute('aria-pressed')).toBe('false')
    fireEvent.click(toggle)
    expect(toggle.getAttribute('aria-pressed')).toBe('true')
    expect(document.body.textContent).toContain(HIDDEN_AMOUNT)
    expect(document.body.textContent).not.toContain('1.234,56')
    expect(calls).toHaveLength(before)
    fireEvent.click(screen.getByRole('button', { name: 'Cancelar transferência' }))
    expect(confirm.mock.calls[0][0]).toMatch(/R\$\s1\.234,56/)
    fireEvent.click(toggle)
    expect(document.body.textContent).toMatch(/R\$\s1\.234,56/)
  })
})
