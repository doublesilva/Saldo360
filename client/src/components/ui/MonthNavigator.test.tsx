import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { MonthNavigator } from './MonthNavigator'
import { PageHeader } from './PageHeader'

afterEach(cleanup)

describe('MonthNavigator', () => {
  it('troca de mês pelas setas, atravessando o ano, e mostra o mês por extenso', () => {
    const onChange = vi.fn()
    const { rerender } = render(<MonthNavigator value="2026-12" current="2026-12" onChange={onChange} />)
    expect(screen.getByRole('button', { name: /dezembro de 2026, escolher outro mês/i }).textContent).toMatch(/dezembro de 2026/i)
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    fireEvent.click(screen.getByRole('button', { name: 'Mês anterior' }))
    expect(onChange.mock.calls).toEqual([['2027-01'], ['2026-11']])
    expect(document.body.textContent).not.toMatch(/\d{4}-\d{2}/)
    // "Mês atual" só aparece fora do mês atual e volta para ele.
    expect(screen.queryByRole('button', { name: 'Mês atual' })).toBeNull()
    rerender(<MonthNavigator value="2027-03" current="2026-12" onChange={onChange} />)
    fireEvent.click(screen.getByRole('button', { name: 'Mês atual' }))
    expect(onChange).toHaveBeenLastCalledWith('2026-12')
  })

  it('pelo teclado: o nome abre a escolha, Enter no campo aplica e Esc fecha devolvendo o foco', async () => {
    const onChange = vi.fn()
    render(<MonthNavigator value="2026-12" current="2026-12" onChange={onChange} />)
    const buttons = screen.getAllByRole('button').map(b => b.getAttribute('aria-label'))
    expect(buttons[0]).toBe('Mês anterior') // a ordem de foco segue a leitura
    expect(buttons[1]).toMatch(/^dezembro de 2026, escolher outro mês$/i)
    expect(buttons[2]).toBe('Próximo mês')
    fireEvent.click(screen.getByRole('button', { name: /escolher outro mês/ }))
    const input = screen.getByLabelText('Escolher mês') as HTMLInputElement
    expect(document.activeElement).toBe(input)
    fireEvent.keyDown(input, { key: 'Escape' })
    await new Promise(resolve => requestAnimationFrame(resolve))
    expect(screen.queryByLabelText('Escolher mês')).toBeNull()
    expect(document.activeElement).toBe(screen.getByRole('button', { name: /escolher outro mês/ }))
    expect(onChange).not.toHaveBeenCalled()

    fireEvent.click(screen.getByRole('button', { name: /escolher outro mês/ }))
    fireEvent.change(screen.getByLabelText('Escolher mês'), { target: { value: '2027-05' } })
    expect(onChange).toHaveBeenCalledWith('2027-05')
    fireEvent.click(screen.getByRole('button', { name: /escolher outro mês/ }))
    fireEvent.change(screen.getByLabelText('Escolher mês'), { target: { value: '' } }) // campo limpo não troca o mês
    expect(onChange).toHaveBeenCalledTimes(1)
  })
})

describe('PageHeader', () => {
  it('reúne contexto e ações sem repetir o título da página, com a ação principal por último', () => {
    render(<PageHeader label="Contexto do orçamento" context={<span>Contexto</span>} secondary={<button type="button">Secundária</button>} primary={<button type="button">Principal</button>} />)
    const group = screen.getByRole('group', { name: 'Contexto do orçamento' })
    expect(group.querySelector('h1, h2, h3')).toBeNull()
    expect(Array.from(group.querySelectorAll('button')).map(b => b.textContent)).toEqual(['Secundária', 'Principal'])
  })

  it('sem ações não desenha a área de ações', () => {
    render(<PageHeader label="Só contexto" context={<span>Contexto</span>} />)
    expect(screen.getByRole('group', { name: 'Só contexto' }).querySelector('.page-header__actions')).toBeNull()
  })
})
