import { cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { ExitPlanOption, OverdraftExitPlan } from '../api/monthlyPlan'
import { OverdraftExitPlanCard } from './OverdraftExitPlanCard'

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

const text = (element: Element | null) => (element?.textContent ?? '').replace(/[\u00a0\u202f]/g, ' ')
const option = (exitMonth: string, cutMonths: number, monthlyReduction: string, fit: ExitPlanOption['fit'], keepAfterExit = false): ExitPlanOption =>
  ({ exitMonth, cutMonths, monthlyReduction, interestSaved: '300.00', fit, keepAfterExit })
const plan: OverdraftExitPlan = {
  accountId: 'pf', accountName: 'Conta PF', state: 'Ready', basis: 'Targets', startMonth: '2027-01', naturalExit: '2027-06', horizonMonths: 12, chargesIncluded: true, monthsWithoutTargets: [], saved: null,
  options: [option('2027-02', 1, '6000.00', 'Unfeasible'), option('2027-03', 2, '2500.00', 'Commitments', true), option('2027-04', 3, '900.00', 'FreeSpending'), option('2027-05', 4, '400.00', 'FreeSpending')],
}
const saved: OverdraftExitPlan = {
  ...plan, saved: {
    savedOn: '2026-12-22', startMonth: '2027-01', exitMonth: '2027-04', monthlyReduction: '900.00', interestSaved: '300.00', basis: 'Targets', months: [
      { competence: '2027-01', plannedUsed: '5000.00', actualUsed: '5400.00', difference: '400.00', state: 'Behind' },
      { competence: '2027-02', plannedUsed: '3000.00', actualUsed: '4100.00', difference: null, state: 'InProgress' },
      { competence: '2027-04', plannedUsed: '0.00', actualUsed: null, difference: null, state: 'Upcoming' }],
  },
}
const json = (value: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } }))
const open = (data: OverdraftExitPlan, write: () => Promise<Response> = () => json(saved)) => {
  const fetchMock = vi.fn((input: string, init: RequestInit = {}) => String(input).includes('/auth/csrf') ? json({ token: 'csrf' }) : (init.method ?? 'GET') === 'GET' ? json(data) : write())
  vi.stubGlobal('fetch', fetchMock)
  render(<OverdraftExitPlanCard workspaceId="w" scope={{ kind: 'account', accountId: 'pf' }} />)
  return fetchMock
}

describe('Plano de saída do cheque especial', () => {
  it('sugere o prazo mais curto que cabe no gasto livre e mostra redução, economia e mês de saída', async () => {
    open(plan)
    expect(await screen.findByLabelText('Quero sair em')).toHaveProperty('value', '2027-04')
    const card = text(screen.getByRole('region', { name: /Plano de saída/ }))
    expect(card).toContain('gastando até as metas do orçamento, a conta sai em junho de 2027')
    expect(card).toContain('Reduzir por mêsR$ 900,00')
    expect(card).toContain('Economia de juros e IOF em 12 mesesR$ 300,00')
    expect(card).toContain('Primeiro mês fora do limiteabril de 2027')
    expect(card).toContain('Cabe no gasto livre')
  })

  it('informa o prazo inviável e não deixa salvar', async () => {
    open(plan)
    fireEvent.change(await screen.findByLabelText('Quero sair em'), { target: { value: '2027-02' } })
    expect(screen.getByText(/passa de todo o gasto previsto de pelo menos um mês até lá/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Salvar plano' })).toBeNull()
    fireEvent.change(screen.getByLabelText('Quero sair em'), { target: { value: '2027-03' } })
    expect(screen.getByText(/também é preciso rever compromissos/)).toBeTruthy()
    expect(screen.getByText(/mantenha a redução/)).toBeTruthy()
  })

  it('diz quando nenhum prazo é viável', async () => {
    open({ ...plan, options: plan.options.map(item => ({ ...item, fit: 'Unfeasible' as const })) })
    expect(await screen.findByText(/não basta em nenhum prazo/)).toBeTruthy()
  })

  it('salva a opção mostrada e passa a comparar plano e realizado por mês', async () => {
    const fetchMock = open(plan)
    fireEvent.click(await screen.findByRole('button', { name: 'Salvar plano' }))
    const rows = within(await screen.findByRole('table', { name: 'Uso do limite no fim de cada mês' })).getAllByRole('row').slice(1).map(text)
    expect(rows).toEqual(['jan/27Acima do planoR$ 5.000,00R$ 5.400,00R$ 400,00 a mais', 'fev/27Mês atualR$ 3.000,00R$ 4.100,00hoje', 'abr/27PrevistoR$ 0,00—'])
    const post = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')!
    expect(JSON.parse(String(post[1]!.body))).toEqual({ accountId: 'pf', exitMonth: '2027-04', monthlyReduction: '900.00' })
  })

  it('se a projeção mudou, avisa e recarrega os valores', async () => {
    const fetchMock = open(plan, () => json({ title: 'A projeção mudou desde que a tela foi aberta. Confira o novo valor antes de salvar.', status: 409 }, 409))
    fireEvent.click(await screen.findByRole('button', { name: 'Salvar plano' }))
    expect(text(await screen.findByRole('alert'))).toContain('A projeção mudou')
    const reads = () => fetchMock.mock.calls.filter(([url, init]) => String(url).includes('exit-plan') && !init?.method).length
    const before = reads()
    fireEvent.click(screen.getByRole('button', { name: 'Atualizar os valores' }))
    expect(await screen.findByLabelText('Quero sair em')).toBeTruthy()
    expect(reads()).toBe(before + 1)
  })

  it('só encerra o plano depois de confirmar', async () => {
    const fetchMock = open(saved, () => json(plan))
    fireEvent.click(await screen.findByRole('button', { name: 'Encerrar plano' }))
    expect(fetchMock.mock.calls.some(([, init]) => init?.method === 'DELETE')).toBe(false)
    fireEvent.click(screen.getByRole('button', { name: 'Encerrar' }))
    expect(await screen.findByRole('button', { name: 'Salvar plano' })).toBeTruthy()
  })

  it('no consolidado pede uma conta e não consulta', () => {
    const fetchMock = vi.fn(); vi.stubGlobal('fetch', fetchMock)
    render(<OverdraftExitPlanCard workspaceId="w" scope={{ kind: 'all' }} />)
    expect(screen.getByText(/Escolha uma conta/)).toBeTruthy()
    expect(fetchMock).not.toHaveBeenCalled()
  })
})
