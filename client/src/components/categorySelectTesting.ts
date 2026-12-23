import { fireEvent, within } from '@testing-library/react'

/** Apoio de testes do CategorySelect: textos oferecidos na lista (abre, lê e fecha). */
export function categoryOptionsOf(input: HTMLElement): string[] {
  fireEvent.click(input)
  const list = input.parentElement!.querySelector<HTMLElement>('[role="listbox"]')
  const texts = list ? within(list).getAllByRole('option').map((option) => option.textContent ?? '') : []
  fireEvent.keyDown(input, { key: 'Escape' })
  return texts
}

/** Abre a lista e escolhe a opção com exatamente esse texto. */
export function chooseCategory(input: HTMLElement, text: string) {
  fireEvent.click(input)
  fireEvent.click(within(input.parentElement!).getByRole('option', { name: text }))
}
