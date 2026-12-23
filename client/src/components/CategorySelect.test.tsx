import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { FinancialCategory } from '../api/categories'
import { CategorySelect } from './CategorySelect'
import { categoryOptionsOf } from './categorySelectTesting'

const base = { type: 'Expense' as const, isActive: true, createdAt: '2026-10-01T00:00:00Z' }
const categories: FinancialCategory[] = [
  { ...base, id: 'ali', name: 'Alimentação' },
  { ...base, id: 'mer', name: 'Mercado e feira', parentCategoryId: 'ali', parentName: 'Alimentação' },
  { ...base, id: 'mor', name: 'Moradia' },
  { ...base, id: 'vel', name: 'Antiga', isActive: false },
  { ...base, id: 'sal', name: 'Salário', type: 'Income' },
]
const changed = vi.fn()
function Field({ initial = '', clearable = false, required = false, keepId }: { initial?: string; clearable?: boolean; required?: boolean; keepId?: string }) {
  const [value, setValue] = useState(initial)
  return <form onSubmit={(event) => { event.preventDefault(); changed('enviado') }}>
    <label htmlFor="c">Categoria</label>
    <CategorySelect id="c" categories={categories} type="Expense" keepId={keepId} value={value} emptyLabel="Escolha" clearable={clearable} required={required} onChange={(id) => { changed(id); setValue(id) }} />
    <button type="submit">Salvar</button>
  </form>
}
const input = () => screen.getByLabelText<HTMLInputElement>('Categoria')
const type = (value: string) => fireEvent.change(input(), { target: { value } })
const texts = () => screen.queryAllByRole('option').map((option) => option.textContent)

afterEach(() => { cleanup(); changed.mockReset() })

describe('CategorySelect', () => {
  it('busca sem acento por principal e subcategoria e só muda o valor ao escolher', () => {
    render(<Field />)
    fireEvent.click(input())
    expect(texts()).toEqual(['Alimentação', 'Alimentação / Mercado e feira', 'Moradia'])
    type('feira ALIMENTACAO')
    expect(texts()).toEqual(['Alimentação / Mercado e feira'])
    expect(changed).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('option'))
    expect(changed.mock.calls).toEqual([['mer']])
    expect(input().value).toBe('Alimentação / Mercado e feira')
    expect(screen.queryByRole('listbox')).toBeNull()
  })

  it('pelo teclado: setas percorrem, Enter escolhe sem enviar o formulário e Esc descarta o que foi digitado', () => {
    render(<Field initial="mor" />)
    fireEvent.keyDown(input(), { key: 'ArrowDown' })
    expect(document.getElementById(input().getAttribute('aria-activedescendant')!)!.textContent).toBe('Moradia')
    type('merc')
    fireEvent.keyDown(input(), { key: 'Escape' })
    expect(input().value).toBe('Moradia')
    fireEvent.keyDown(input(), { key: 'ArrowDown' })
    fireEvent.keyDown(input(), { key: 'ArrowDown' })
    fireEvent.keyDown(input(), { key: 'Enter' })
    expect(changed.mock.calls).toEqual([['ali']])
  })

  it('texto digitado e não escolhido é descartado ao clicar fora, e a busca sem resultado é dita', () => {
    render(<Field />)
    type('xyz')
    expect(screen.getByRole('status').textContent).toBe('Nenhuma categoria com “xyz”.')
    fireEvent.click(document.body)
    expect(input().value).toBe('')
    expect(changed).not.toHaveBeenCalled()
  })

  it('obrigatória e vazia, não deixa enviar; escolhida, deixa', () => {
    render(<Field required />)
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(changed).not.toHaveBeenCalled()
    fireEvent.click(input())
    fireEvent.click(screen.getByRole('option', { name: 'Moradia' }))
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(changed.mock.calls).toEqual([['mor'], ['enviado']])
  })

  it('mantém a inativa que o registro já usa e só oferece limpar quando permitido', () => {
    const view = render(<Field initial="vel" keepId="vel" />)
    expect(input().value).toBe('Antiga — inativa')
    expect(categoryOptionsOf(input())).not.toContain('Escolha')
    view.unmount()
    render(<Field initial="mor" clearable />)
    expect(categoryOptionsOf(input())[0]).toBe('Escolha')
    fireEvent.click(input())
    fireEvent.click(screen.getByRole('option', { name: 'Escolha' }))
    expect(changed.mock.calls).toEqual([['']])
  })
})
