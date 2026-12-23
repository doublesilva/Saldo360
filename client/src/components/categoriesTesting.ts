import { fireEvent, screen, within } from '@testing-library/react'

/** Apoio de testes da tela Categorias: as ações de cada linha ficam no menu "Mais ações" e as subcategorias começam recolhidas. */
const triggerOf = (row: HTMLElement) => within(row).getAllByRole('button', { name: /^Mais ações:/ })[0]

export function act(row: HTMLElement, action: string) {
  fireEvent.click(triggerOf(row))
  fireEvent.click(within(row).getByRole('menuitem', { name: action }))
}

export function actionsIn(row: HTMLElement): string[] {
  fireEvent.click(triggerOf(row))
  const labels = within(row).getAllByRole('menuitem').map((item) => item.textContent ?? '')
  fireEvent.click(triggerOf(row))
  return labels
}

export async function openSubs(parent: string) {
  fireEvent.click(await screen.findByRole('button', { name: new RegExp(`^Subcategorias de ${parent}:`) }))
}
