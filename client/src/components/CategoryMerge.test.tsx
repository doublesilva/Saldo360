import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import type { CategoryMergePreview, FinancialCategory } from '../api/categories'
import { Categories } from './Categories'
import { act, actionsIn } from './categoriesTesting'
import { categoryOptionsOf, chooseCategory } from './categorySelectTesting'

const category = (id: string, name: string, extra: Partial<FinancialCategory> = {}): FinancialCategory =>
  ({ id, name, type: 'Expense', isActive: true, isAvailable: true, createdAt: '2026-10-10T00:00:00Z', ...extra })
const farmacia = category('a', 'Farmácia')
const saude = category('b', 'Saúde')
const salario = category('c', 'Salário', { type: 'Income' })
const antiga = category('d', 'Remédios', { isActive: false, isAvailable: false, mergedIntoCategoryId: 'b' })

const preview: CategoryMergePreview = {
  source: { id: 'a', label: 'Farmácia', isEssential: false, isIndependentIncome: false }, target: { id: 'b', label: 'Saúde', isEssential: false, isIndependentIncome: false },
  changes: [{ source: 'transactions', label: 'Lançamentos', count: 7 }, { source: 'cardPurchases', label: 'Compras no cartão', count: 3 }],
  totalRecords: 10, officialInvoiceRecords: 0, goalsChoiceRequired: false, canKeepSourceGoals: true, blocker: null,
}
const merge = { id: 'm1', sourceCategoryId: 'a', source: 'Farmácia', targetCategoryId: 'b', target: 'Saúde', recordCount: 10, createdAt: '2026-12-23T12:00:00Z', undoBlocker: null }

function mockApi({ previews = [preview], mergeStatus = 200, undo = { restored: 10, kept: 0 }, merges = [merge] as unknown[] } = {}) {
  const posts: { url: string; body: unknown }[] = []
  let read = 0
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
    if (init?.method === 'POST') {
      posts.push({ url, body: init.body ? JSON.parse(String(init.body)) : null })
      if (url.endsWith('/undo')) return Response.json(undo)
      return mergeStatus === 200 ? Response.json(merge) : Response.json({ code: 'CATEGORY_MERGE_PREVIEW_CHANGED', title: 'Os registros mudaram depois da prévia.' }, { status: mergeStatus })
    }
    if (url.includes('/merge-preview')) return Response.json(previews[Math.min(read++, previews.length - 1)])
    if (url.endsWith('/merges')) return Response.json(merges)
    return Response.json(url.includes('includeInactive=true') ? [farmacia, saude, salario, antiga] : [farmacia, saude, salario])
  }))
  return posts
}

const rowOf = async (name: string) => (await screen.findByText(name, { selector: '.category__name' })).closest('li')!

async function openForm() {
  render(<Categories workspaceId="f1" />)
  act(await rowOf('Farmácia'), 'Juntar com outra')
  return screen.getByRole('region', { name: 'Juntar Farmácia com outra categoria' })
}

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

it('mostra o que muda antes de juntar, envia o total conferido e oferece desfazer', async () => {
  const posts = mockApi()
  const form = await openForm()
  const field = within(form).getByRole('combobox')
  expect(document.activeElement).toBe(field)
  expect(categoryOptionsOf(field)).toEqual(['Saúde'])
  expect(within(form).queryByRole('button', { name: 'Juntar categorias' })).toBeNull()

  chooseCategory(field, 'Saúde')
  expect(await within(form).findByText('10 registros passam de “Farmácia” para “Saúde”:')).toBeTruthy()
  expect(within(form).getAllByRole('definition').map((item) => item.textContent)).toEqual(['7', '3'])
  expect(posts).toEqual([])

  fireEvent.click(within(form).getByRole('button', { name: 'Juntar categorias' }))
  expect(await screen.findByText('“Farmácia” foi juntada a “Saúde”: 10 registros.')).toBeTruthy()
  expect(posts).toEqual([{ url: '/api/financial-workspaces/f1/categories/a/merge', body: { targetCategoryId: 'b', keepGoals: null, expectedRecords: 10 } }])

  fireEvent.click(screen.getByRole('button', { name: 'Desfazer fusão' }))
  expect(await screen.findByText('Fusão desfeita: 10 registros de volta em “Farmácia”.')).toBeTruthy()
  expect(posts[1].url).toBe('/api/financial-workspaces/f1/categories/merges/m1/undo')
})

it('com meta nas duas, só junta depois da escolha', async () => {
  const posts = mockApi({ previews: [{ ...preview, goalsChoiceRequired: true, officialInvoiceRecords: 2 }] })
  const form = await openForm()
  chooseCategory(within(form).getByRole('combobox'), 'Saúde')
  const button = await within(form).findByRole<HTMLButtonElement>('button', { name: 'Juntar categorias' })
  expect(button.disabled).toBe(true)
  expect(within(form).getByText(/2 estão em faturas fechadas/)).toBeTruthy()

  fireEvent.click(within(form).getByLabelText('A de “Farmácia”'))
  fireEvent.click(button)
  await waitFor(() => expect(posts[0].body).toEqual({ targetCategoryId: 'b', keepGoals: 'Source', expectedRecords: 10 }))
})

it('explica o impedimento e não oferece juntar', async () => {
  mockApi({ previews: [{ ...preview, blocker: 'Esta categoria tem subcategorias.' }] })
  const form = await openForm()
  chooseCategory(within(form).getByRole('combobox'), 'Saúde')
  expect((await within(form).findByRole('alert')).textContent).toBe('Esta categoria tem subcategorias.')
  expect(within(form).queryByRole('button', { name: 'Juntar categorias' })).toBeNull()
})

it('se os registros mudaram, avisa e refaz a prévia', async () => {
  mockApi({ previews: [preview, { ...preview, totalRecords: 11 }], mergeStatus: 409 })
  const form = await openForm()
  chooseCategory(within(form).getByRole('combobox'), 'Saúde')
  fireEvent.click(await within(form).findByRole('button', { name: 'Juntar categorias' }))
  expect(await within(form).findByText('Os registros mudaram depois da prévia.')).toBeTruthy()
  expect(await within(form).findByText('11 registros passam de “Farmácia” para “Saúde”:')).toBeTruthy()
})

it('a categoria juntada diz com qual e não tem ações; a lista de fusões desfaz e conta o que ficou', async () => {
  mockApi({ undo: { restored: 9, kept: 1 }, merges: [merge, { ...merge, id: 'm0', source: 'Remédios', undoBlocker: 'Desfaça primeiro a fusão mais recente.' }] })
  render(<Categories workspaceId="f1" />)
  fireEvent.click(await screen.findByLabelText('Mostrar categorias inativas'))
  const row = (await screen.findByText('(junta com Saúde)')).closest('li')!
  expect(within(row).queryByRole('button')).toBeNull()
  expect(actionsIn(await rowOf('Farmácia'))).toContain('Juntar com outra')

  fireEvent.click(screen.getByRole('button', { name: 'Fusões feitas' }))
  const list = await screen.findByRole('region', { name: 'Fusões feitas' })
  expect(await within(list).findByText(/Desfaça primeiro a fusão mais recente/)).toBeTruthy()
  expect(within(list).queryByRole('button', { name: 'Desfazer a fusão de Remédios' })).toBeNull()
  fireEvent.click(within(list).getByRole('button', { name: 'Desfazer a fusão de Farmácia' }))
  expect(await screen.findByText(/9 registros de volta em “Farmácia”\. 1 registro não voltou/)).toBeTruthy()
})
