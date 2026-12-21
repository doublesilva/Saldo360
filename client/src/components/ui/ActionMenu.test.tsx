import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ActionMenu } from './ActionMenu'

afterEach(cleanup)

const trigger = () => screen.getByRole('button', { name: 'Mais ações: Internet' })
const setup = () => {
  const edit = vi.fn(); const archive = vi.fn()
  render(<><ActionMenu label="Internet" actions={[{ label: 'Editar', onSelect: edit }, { label: 'Pausar', onSelect: vi.fn(), disabled: true }, { label: 'Arquivar', onSelect: archive, destructive: true }]} /><button type="button">Fora</button></>)
  return { edit, archive }
}

describe('ActionMenu', () => {
  it('abre pelo botão, leva o foco à primeira ação e fecha ao escolher, devolvendo o foco', () => {
    const { archive } = setup()
    expect(trigger().getAttribute('aria-haspopup')).toBe('menu'); expect(trigger().getAttribute('aria-expanded')).toBe('false')
    fireEvent.click(trigger())
    expect(trigger().getAttribute('aria-expanded')).toBe('true')
    expect(screen.getByRole('menu', { name: 'Ações de Internet' })).toBeTruthy()
    expect(document.activeElement?.textContent).toBe('Editar')
    expect(screen.getByRole('menuitem', { name: 'Arquivar' }).className).toContain('action-menu__item--danger')
    fireEvent.click(screen.getByRole('menuitem', { name: 'Arquivar' }))
    expect(archive).toHaveBeenCalledTimes(1)
    expect(screen.queryByRole('menu')).toBeNull(); expect(document.activeElement).toBe(trigger())
  })

  it('setas, Home e End percorrem só as ações disponíveis; Esc fecha e devolve o foco', () => {
    setup()
    fireEvent.keyDown(trigger(), { key: 'ArrowDown' })
    const menu = screen.getByRole('menu')
    fireEvent.keyDown(menu, { key: 'ArrowDown' }); expect(document.activeElement?.textContent).toBe('Arquivar') // pula a desabilitada
    fireEvent.keyDown(menu, { key: 'ArrowDown' }); expect(document.activeElement?.textContent).toBe('Editar') // volta ao início
    fireEvent.keyDown(menu, { key: 'ArrowUp' }); expect(document.activeElement?.textContent).toBe('Arquivar')
    fireEvent.keyDown(menu, { key: 'Home' }); expect(document.activeElement?.textContent).toBe('Editar')
    fireEvent.keyDown(menu, { key: 'End' }); expect(document.activeElement?.textContent).toBe('Arquivar')
    fireEvent.keyDown(menu, { key: 'Escape' })
    expect(screen.queryByRole('menu')).toBeNull(); expect(document.activeElement).toBe(trigger())
  })

  it('fecha com clique fora e com Tab; sem ações não aparece', () => {
    setup()
    fireEvent.click(trigger()); fireEvent.pointerDown(screen.getByRole('button', { name: 'Fora' }))
    expect(screen.queryByRole('menu')).toBeNull()
    fireEvent.click(trigger()); fireEvent.keyDown(screen.getByRole('menu'), { key: 'Tab' })
    expect(screen.queryByRole('menu')).toBeNull()
    cleanup()
    render(<ActionMenu label="Vazio" actions={[]} />)
    expect(screen.queryByRole('button')).toBeNull()
  })
})
