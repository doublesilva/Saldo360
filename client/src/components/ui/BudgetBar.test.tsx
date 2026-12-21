import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { BudgetBar } from './BudgetBar'

afterEach(cleanup)

const bar = () => screen.getByRole('progressbar', { name: 'Total previsto' })
const legend = () => (screen.getByRole('list', { name: 'Composição da barra' }).textContent ?? '').replace(/\s/g, ' ')
const piece = (name: string) => bar().querySelector(`.budget-bar__${name}`) as HTMLElement | null

describe('BudgetBar', () => {
  it('dentro da meta: a barra vale a meta, com o realizado e o ainda previsto, sem trecho de excesso', () => {
    render(<BudgetBar label="Total previsto" realized="500.00" projected="750.00" target="1000.00" percent="75.0" exceeded={false} legend />)
    expect(bar().style.getPropertyValue('--bar-whole')).toBe('1000.00')
    expect(piece('realized')?.style.getPropertyValue('--bar-part')).toBe('500.00')
    expect(piece('projected')?.style.getPropertyValue('--bar-part')).toBe('750.00')
    expect(piece('over')).toBeNull()
    expect(bar().getAttribute('aria-valuenow')).toBe('75')
    expect(bar().getAttribute('aria-valuetext')).toBe('75,0% da meta')
    expect(legend()).toBe('Realizado R$ 500,00Ainda previsto R$ 250,00')
  })

  it('acima da meta: a barra vale o projetado e o excesso começa no corte da meta', () => {
    render(<BudgetBar label="Total previsto" realized="900.00" projected="1200.00" target="1000.00" percent="120.0" exceeded legend />)
    expect(bar().style.getPropertyValue('--bar-whole')).toBe('1200.00')
    expect(piece('over')?.style.getPropertyValue('--bar-part')).toBe('1000.00')
    expect(bar().getAttribute('aria-valuenow')).toBe('100')
    expect(legend()).toBe('Realizado R$ 900,00Ainda previsto R$ 300,00Acima da meta')
  })

  it('sem meta, com meta zero sem gasto ou com valor negativo: só o trilho, sem legenda', () => {
    const { rerender } = render(<BudgetBar label="Total previsto" realized="100.00" projected="100.00" target={null} percent={null} exceeded={false} valueText="Meta não configurada" legend />)
    expect(bar().children).toHaveLength(0); expect(bar().getAttribute('aria-valuenow')).toBe('0'); expect(bar().getAttribute('aria-valuetext')).toBe('Meta não configurada')
    expect(screen.queryByRole('list')).toBeNull()
    rerender(<BudgetBar label="Total previsto" realized="0.00" projected="0.00" target="0.00" percent={null} exceeded={false} legend />)
    expect(bar().children).toHaveLength(0)
    rerender(<BudgetBar label="Total previsto" realized="-50.00" projected="100.00" target="1000.00" percent="10.0" exceeded={false} legend />)
    expect(bar().children).toHaveLength(0)
  })
})
