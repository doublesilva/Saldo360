import { cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, expect, it } from 'vitest'
import { FinancialPosition } from './FinancialPosition'

afterEach(cleanup)

it('compara avaliações por data e mantém os indicadores sem premissas como indisponíveis', () => {
  render(<FinancialPosition allocated="800.00" asOf="2026-11-28" />)
  fireEvent.click(screen.getByText('Planejar patrimônio, reserva e renda independente'))
  const set = (name: string, value: string) => fireEvent.change(screen.getByLabelText(name, { exact: true }), { target: { value } })
  const form = screen.getByRole('button', { name: 'Comparar avaliação' }).closest('form')!
  set('Dinheiro disponível', '1.000,00')
  set('Demais ativos na data', '5.000,00')
  set('Saldo devedor total', '1.500,00')
  fireEvent.submit(form)
  expect(screen.getByText('Cobertura da reserva: Indisponível')).toBeTruthy()
  set('Data da avaliação', '2026-12-28')
  set('Dinheiro disponível', '2.000,00')
  set('Despesa essencial mensal', '500,00')
  set('Reserva líquida incluída no dinheiro disponível', '1.000,00')
  set('Meta de reserva em meses', '3')
  set('Renda líquida mensal recorrente independente do trabalho', '250,00')
  fireEvent.submit(form)
  const history = screen.getByRole('region', { name: 'Histórico das avaliações' })
  expect(within(history).getAllByRole('row')).toHaveLength(3)
  expect(within(history).getByText('R$ 5.500,00')).toBeTruthy()
  expect(screen.getByText(/Cobertura da reserva: 2,00 meses/)).toBeTruthy()
  expect(screen.getByText(/renda independente: 50,00%/)).toBeTruthy()
})
