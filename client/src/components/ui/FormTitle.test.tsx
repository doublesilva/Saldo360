import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, expect, it } from 'vitest'
import { FormTitle } from './FormTitle'

afterEach(cleanup)

function Screen({ replacesList }: { replacesList: boolean }) {
  const [open, setOpen] = useState(false)
  return <>
    <header className="app-topbar"><h1 tabIndex={-1}>Lançamentos</h1></header>
    {(!open || !replacesList) && <button type="button" onClick={() => setOpen(true)}>Novo</button>}
    {open && <form><FormTitle>Novo lançamento</FormTitle><button type="button" onClick={() => setOpen(false)}>Voltar</button></form>}
  </>
}
const openForm = () => { const button = screen.getByRole('button', { name: 'Novo' }); button.focus(); fireEvent.click(button) }

it('leva o foco ao título ao abrir e o devolve ao botão que abriu', async () => {
  render(<Screen replacesList={false} />)
  openForm()
  expect(document.activeElement).toBe(screen.getByRole('heading', { level: 2, name: 'Novo lançamento' }))
  const back = screen.getByRole('button', { name: 'Voltar' }); back.focus(); fireEvent.click(back)
  await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Novo' })))
})

it('quando o formulário substituiu a lista, o foco volta ao título da página', async () => {
  render(<Screen replacesList />)
  openForm()
  expect(document.activeElement?.textContent).toBe('Novo lançamento')
  const back = screen.getByRole('button', { name: 'Voltar' }); back.focus(); fireEvent.click(back)
  await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { level: 1 })))
})
