import { cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { FinancialList } from './FinancialList'

afterEach(cleanup)

interface Item { id: string; name: string; amount: string; date: string }
const items = (quantity: number): Item[] => Array.from({ length: quantity }, (_, index) => ({ id: `i${index + 1}`, name: `Item ${index + 1}`, amount: `R$ ${index + 1},00`, date: '10/12/2026' }))
const renderList = (list: Item[], onOpen = vi.fn(), selectedKey: string | null = null) => {
  render(<FinancialList label="Itens" nameHeader="Descrição" items={list} rowKey={item => item.id} name={item => item.name} detail={() => 'Despesa'} selectedKey={selectedKey} onOpen={onOpen}
    count={quantity => `${quantity} ${quantity === 1 ? 'item' : 'itens'}`} total={<p>Total do servidor</p>}
    columns={[{ header: 'Data', cell: item => item.date }, { header: 'Valor', cell: item => item.amount, amount: true }, { header: 'Ação', cell: () => <button type="button">Pausar</button> }]} />)
  return onOpen
}

describe('FinancialList', () => {
  it('tabela com nome na primeira coluna, valor alinhado como valor e cabeçalho com quantidade e total', () => {
    renderList(items(2))
    const table = screen.getByRole('table', { name: 'Itens' })
    expect(within(table).getAllByRole('columnheader').map(cell => cell.textContent)).toEqual(['Descrição', 'Data', 'Valor', 'Ação'])
    const row = screen.getByRole('button', { name: 'Item 1' }).closest('tr') as HTMLElement
    expect(within(row).getAllByRole('cell').map(cell => cell.className)).toEqual(['financial-list__meta', 'financial-list__amount', 'financial-list__meta'])
    expect(screen.getByText('2 itens')).toBeTruthy(); expect(screen.getByText('Total do servidor')).toBeTruthy()
  })

  it('a linha inteira e o nome abrem o detalhe; os controles da linha não', () => {
    const onOpen = renderList(items(1), vi.fn(), 'i1')
    const row = screen.getByRole('button', { name: 'Item 1' }).closest('tr') as HTMLElement
    expect(row.className).toContain('financial-list__row--selected'); expect(screen.getByRole('button', { name: 'Item 1' }).getAttribute('aria-expanded')).toBe('true')
    fireEvent.click(within(row).getAllByRole('cell')[0]); expect(onOpen).toHaveBeenCalledTimes(1)
    fireEvent.click(screen.getByRole('button', { name: 'Item 1' })); expect(onOpen).toHaveBeenCalledTimes(2)
    fireEvent.click(screen.getByRole('button', { name: 'Pausar' })); expect(onOpen).toHaveBeenCalledTimes(2)
  })

  it('vinte e cinco por página, com a posição dita em texto', () => {
    renderList(items(30))
    expect(screen.getAllByRole('row')).toHaveLength(26) // cabeçalho + 25
    const pages = screen.getByRole('navigation', { name: 'Páginas de Itens' })
    expect(pages.textContent).toContain('1–25 de 30'); expect((within(pages).getByRole('button', { name: 'Anterior' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(within(pages).getByRole('button', { name: 'Próxima' }))
    expect(pages.textContent).toContain('26–30 de 30'); expect(screen.getByRole('button', { name: 'Item 26' })).toBeTruthy()
    cleanup(); renderList(items(25))
    expect(screen.queryByRole('navigation')).toBeNull()
  })
})
