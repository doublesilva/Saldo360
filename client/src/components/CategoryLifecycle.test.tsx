import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { CategoryImpact, DefaultCategoriesPreview, FinancialCategory } from '../api/categories'
import { Categories } from './Categories'
import { act, actionsIn, openSubs } from './categoriesTesting'

const base = '/api/financial-workspaces/f1/categories'
const moradia: FinancialCategory = { id: 'c1', name: 'Moradia', type: 'Expense', isActive: true, createdAt: '2026-10-10T00:00:00Z' }
const energia: FinancialCategory = {
  id: 'c2',
  name: 'Energia',
  type: 'Expense',
  isActive: true,
  createdAt: '2026-10-10T00:00:00Z',
  parentCategoryId: 'c1',
  parentName: 'Moradia',
}
const lazer: FinancialCategory = { ...moradia, id: 'c3', name: 'Lazer' }

const noImpact = (category: FinancialCategory, subcategoryCount = 0): CategoryImpact => ({
  categoryId: category.id,
  name: category.name,
  isSubcategory: Boolean(category.parentCategoryId),
  subcategoryCount,
  references: [],
  activeDependencies: [],
  totalReferences: 0,
  canDelete: true,
  canDeactivate: true,
})

type Call = { url: string; init?: RequestInit }

interface Options {
  categories?: FinancialCategory[]
  impacts?: Record<string, CategoryImpact>
  deleteResponse?: () => Response
  putResponse?: () => Response
  preview?: DefaultCategoriesPreview
}

function mockApi(options: Options = {}) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      calls.push({ url, init })
      if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
      if (url.endsWith('/impact')) return Response.json(options.impacts?.[url.split('/').at(-2)!])
      if (url.endsWith('/defaults') && init?.method === 'POST')
        return Response.json({ categoriesCreated: 12, subcategoriesCreated: 30, applied: options.preview })
      if (url.endsWith('/defaults')) return Response.json(options.preview)
      if (init?.method === 'DELETE') return options.deleteResponse?.() ?? new Response(null, { status: 204 })
      if (init?.method === 'PUT') return options.putResponse?.() ?? Response.json({ ...moradia, isActive: false })
      return Response.json(options.categories ?? [moradia, energia, lazer])
    }),
  )
  return calls
}

const writes = (calls: Call[]) => calls.filter((c) => ['POST', 'PUT', 'DELETE'].includes(c.init?.method ?? ''))
const itemOf = async (name: string) => (await screen.findByText(name)).closest('li')!

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Categories: excluir e inativar com proteção de vínculos', () => {
  it('exclui uma categoria sem vínculos após confirmar, com CSRF', async () => {
    const calls = mockApi({ impacts: { c3: noImpact(lazer) } })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<Categories workspaceId="f1" />)

    act(await itemOf('Lazer'), 'Excluir')

    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    expect(confirm).toHaveBeenCalledWith(expect.stringContaining('Excluir "Lazer"?'))
    const [request] = writes(calls)
    expect(request.url).toBe(`${base}/c3`)
    expect(request.init!.method).toBe('DELETE')
    expect((request.init!.headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('csrf')
  })

  it('não exclui quando o usuário não confirma', async () => {
    const calls = mockApi({ impacts: { c3: noImpact(lazer) } })
    vi.spyOn(window, 'confirm').mockReturnValue(false)
    render(<Categories workspaceId="f1" />)

    act(await itemOf('Lazer'), 'Excluir')

    await waitFor(() => expect(calls.some((c) => c.url.endsWith('/c3/impact'))).toBe(true))
    expect(writes(calls)).toHaveLength(0)
  })

  it('mostra o impacto nas subcategorias e só então envia a confirmação explícita', async () => {
    const calls = mockApi({ impacts: { c1: noImpact(moradia, 1) } })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<Categories workspaceId="f1" />)

    act(await itemOf('Moradia'), 'Excluir')

    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    expect(confirm).toHaveBeenCalledWith(expect.stringContaining('e as suas 1 subcategorias'))
    expect(writes(calls)[0].url).toBe(`${base}/c1?confirmSubcategories=true`)
  })

  it('com vínculos explica o impedimento, lista os registros e oferece inativar sem apagar nada', async () => {
    const used: CategoryImpact = {
      ...noImpact(lazer),
      references: [
        { source: 'transactions', label: 'Lançamentos', count: 12 },
        { source: 'plannedTransactions', label: 'Previsões', count: 3 },
      ],
      totalReferences: 15,
      canDelete: false,
    }
    const calls = mockApi({ impacts: { c3: used } })
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<Categories workspaceId="f1" />)

    act(await itemOf('Lazer'), 'Excluir')

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('Não é possível excluir "Lazer"')
    expect(alert.textContent).toContain('Os registros não são apagados nem reclassificados')
    expect(within(alert).getByText('Lançamentos: 12')).toBeTruthy()
    expect(within(alert).getByText('Previsões: 3')).toBeTruthy()
    expect(writes(calls)).toHaveLength(0)

    fireEvent.click(within(alert).getByRole('button', { name: 'Inativar "Lazer"' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    expect(writes(calls)[0].init!.method).toBe('PUT')
    expect(JSON.parse(String(writes(calls)[0].init!.body))).toEqual({ name: 'Lazer', isActive: false })
  })

  it('inativação impedida por recorrência ativa mostra as configurações que precisam ser resolvidas', async () => {
    const blocked: CategoryImpact = {
      ...noImpact(lazer),
      activeDependencies: [{ kind: 'Recurrence', id: 'r1', description: 'Clube mensal' }],
      canDeactivate: false,
    }
    mockApi({
      putResponse: () =>
        Response.json(
          { code: 'CATEGORY_HAS_ACTIVE_DEPENDENCIES', title: 'Há configurações ativas que usam esta categoria.', impact: blocked },
          { status: 409 },
        ),
    })
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<Categories workspaceId="f1" />)

    act(await itemOf('Lazer'), 'Desativar')

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('Há configurações ativas que usam esta categoria.')
    expect(within(alert).getByText('Recorrência: Clube mensal')).toBeTruthy()
  })

  it('um vínculo surgido durante a exclusão (409) mostra o impedimento em vez de falhar em silêncio', async () => {
    const used: CategoryImpact = {
      ...noImpact(lazer),
      references: [{ source: 'transactions', label: 'Lançamentos', count: 1 }],
      totalReferences: 1,
      canDelete: false,
    }
    mockApi({
      impacts: { c3: noImpact(lazer) },
      deleteResponse: () => Response.json({ code: 'CATEGORY_IN_USE', title: 'Em uso', impact: used }, { status: 409 }),
    })
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<Categories workspaceId="f1" />)

    act(await itemOf('Lazer'), 'Excluir')

    expect((await screen.findByRole('alert')).textContent).toContain('Lançamentos: 1')
  })
})

describe('Categories: Adicionar categorias padrão', () => {
  const preview: DefaultCategoriesPreview = {
    catalogVersion: 1,
    categoriesToCreate: 12,
    subcategoriesToCreate: 30,
    categories: [
      {
        name: 'Alimentação',
        type: 'Expense',
        action: 'Exists',
        existingId: 'x',
        subcategories: [
          { name: 'Mercado e feira', action: 'Exists', existingId: 'y' },
          { name: 'Refeições fora e delivery', action: 'Create' },
        ],
      },
      {
        name: 'Moradia',
        type: 'Expense',
        action: 'ExistsInactive',
        existingId: 'z',
        subcategories: [{ name: 'Contas da casa', action: 'SkippedParentInactive' }],
      },
      { name: 'Rendimentos', type: 'Income', action: 'Create', subcategories: [{ name: 'Rendimentos financeiros', action: 'Create' }] },
    ],
  }

  it('mostra antes o que será adicionado e não grava nada até confirmar', async () => {
    const calls = mockApi({ preview })
    render(<Categories workspaceId="f1" />)
    await itemOf('Lazer')

    fireEvent.click(screen.getByRole('button', { name: 'Adicionar categorias padrão' }))

    const region = await screen.findByRole('region', { name: 'Categorias padrão a adicionar' })
    expect(region.textContent).toContain('Serão adicionadas 12 categorias e 30 subcategorias')
    expect(within(region).getByText('Mercado e feira').closest('li')!.textContent).toContain('já existe')
    expect(within(region).getByText('Moradia').closest('li')!.textContent).toContain('inativa (não será reativada)')
    expect(within(region).getByText('Contas da casa').closest('li')!.textContent).toContain('Não adicionada: categoria principal inativa')
    expect(within(region).getByText('Refeições fora e delivery').closest('li')!.textContent).toContain('será adicionada')
    expect(within(region).getByText('Rendimentos').closest('li')!.textContent).toContain('será adicionada')
    expect(writes(calls)).toHaveLength(0)
  })

  it('aplica só após o clique, com CSRF, informa o resultado e recarrega a lista', async () => {
    const calls = mockApi({ preview })
    render(<Categories workspaceId="f1" />)
    await itemOf('Lazer')
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar categorias padrão' }))
    const region = await screen.findByRole('region', { name: 'Categorias padrão a adicionar' })

    fireEvent.click(within(region).getByRole('button', { name: 'Adicionar ao orçamento' }))

    expect((await screen.findByRole('status')).textContent).toContain('Adicionadas 12 categorias e 30 subcategorias')
    const posts = writes(calls)
    expect(posts).toHaveLength(1)
    expect(posts[0].url).toBe(`${base}/defaults`)
    expect((posts[0].init!.headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('csrf')
    await waitFor(() => expect(calls.filter((c) => c.url === base)).toHaveLength(2))
  })

  it('sem nada a adicionar, informa e não permite aplicar', async () => {
    mockApi({
      preview: {
        catalogVersion: 1,
        categoriesToCreate: 0,
        subcategoriesToCreate: 0,
        categories: [{ name: 'Alimentação', type: 'Expense', action: 'Exists', subcategories: [] }],
      },
    })
    render(<Categories workspaceId="f1" />)
    await itemOf('Lazer')

    fireEvent.click(screen.getByRole('button', { name: 'Adicionar categorias padrão' }))

    const region = await screen.findByRole('region', { name: 'Categorias padrão a adicionar' })
    expect(region.textContent).toContain('Nada será adicionado')
    expect((within(region).getByRole('button', { name: 'Adicionar ao orçamento' }) as HTMLButtonElement).disabled).toBe(true)
  })
})

describe('Categories: entrada que não é receita', () => {
  const resgates: FinancialCategory = { id: 'i1', name: 'Entradas que não são receita', type: 'Income', isActive: true, createdAt: '2026-10-10T00:00:00Z' }
  const cdb: FinancialCategory = { ...resgates, id: 'i2', name: 'Resgate CDB', parentCategoryId: 'i1', parentName: resgates.name }

  it('marca uma principal de receita como "não é receita" após confirmar, enviando nome e situação como estão', async () => {
    const calls = mockApi({ categories: [moradia, resgates, cdb], putResponse: () => Response.json({ ...resgates, excludedFromRevenue: true }) })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    render(<Categories workspaceId="f1" />)

    const item = await itemOf('Entradas que não são receita')
    // Só a principal de receita tem a opção: nem a subcategoria nem a despesa.
    await openSubs(resgates.name)
    expect(actionsIn(screen.getByText('Resgate CDB').closest('li')!)).not.toContain('Não é receita')
    expect(actionsIn(await itemOf('Moradia'))).not.toContain('Não é receita')
    act(item, 'Não é receita')

    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    expect(confirm).toHaveBeenCalledWith(expect.stringContaining('continuam no saldo, mas saem de "Receitas"'))
    const [request] = writes(calls)
    expect(request.url).toBe(`${base}/i1`)
    expect(JSON.parse(String(request.init?.body))).toEqual({ name: 'Entradas que não são receita', isActive: true, excludedFromRevenue: true })
  })

  it('mostra a marcação na principal e na subcategoria e oferece voltar a contar como receita', async () => {
    mockApi({ categories: [{ ...resgates, excludedFromRevenue: true }, { ...cdb, excludedFromRevenue: true }] })
    render(<Categories workspaceId="f1" />)

    const item = await itemOf('Entradas que não são receita')
    await openSubs(resgates.name)
    expect(within(item).getAllByText(/não é receita: fica no saldo, fora de Receitas/)).toHaveLength(2)
    expect(actionsIn(item)).toContain('Contar como receita')
  })
})

describe('Categories: despesa essencial', () => {
  it('marca sem perguntar, enviando nome e situação como estão, e só oferece a marca em despesas', async () => {
    const receita: FinancialCategory = { ...moradia, id: 'i9', name: 'Salário', type: 'Income' }
    const calls = mockApi({ categories: [moradia, lazer, receita], putResponse: () => Response.json({ ...lazer, isEssential: true }) })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    render(<Categories workspaceId="f1" />)

    expect(actionsIn(await itemOf('Salário'))).not.toContain('Marcar essencial')
    act(await itemOf('Lazer'), 'Marcar essencial')

    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    expect(confirm).not.toHaveBeenCalled()
    expect(writes(calls)[0].url).toBe(`${base}/c3`)
    expect(JSON.parse(String(writes(calls)[0].init?.body))).toEqual({ name: 'Lazer', isActive: true, isEssential: true })
  })

  it('com a principal marcada, a subcategoria mostra o efeito herdado e não oferece a marca', async () => {
    mockApi({ categories: [{ ...moradia, isEssential: true }, { ...energia, isEssential: true }] })
    render(<Categories workspaceId="f1" />)

    const item = await itemOf('Moradia')
    await openSubs('Moradia')
    expect(within(item).getAllByText(/\(essencial\)/)).toHaveLength(2)
    expect(actionsIn(item)).toContain('Desmarcar essencial')
    expect(actionsIn(screen.getByText('Energia').closest('li')!).filter((action) => /essencial/.test(action))).toEqual([])
  })
})

describe('Categories: renda independente do trabalho', () => {
  const aluguel: FinancialCategory = { ...moradia, id: 'i1', name: 'Aluguel recebido', type: 'Income' }
  const resgate: FinancialCategory = { ...moradia, id: 'i2', name: 'Resgate', type: 'Income', excludedFromRevenue: true }

  it('marca sem perguntar e só oferece a marca em receitas que contam como receita', async () => {
    const calls = mockApi({ categories: [moradia, aluguel, resgate], putResponse: () => Response.json({ ...aluguel, isIndependentIncome: true }) })
    render(<Categories workspaceId="f1" />)

    expect(actionsIn(await itemOf('Moradia'))).not.toContain('Marcar renda independente')
    expect(actionsIn(await itemOf('Resgate'))).not.toContain('Marcar renda independente')
    act(await itemOf('Aluguel recebido'), 'Marcar renda independente')

    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    expect(JSON.parse(String(writes(calls)[0].init?.body))).toEqual({ name: 'Aluguel recebido', isActive: true, isIndependentIncome: true })
  })

  it('com a principal marcada, a subcategoria mostra o efeito herdado e não oferece a marca', async () => {
    mockApi({ categories: [{ ...aluguel, isIndependentIncome: true }, { ...aluguel, id: 'i3', name: 'Sala', parentCategoryId: 'i1', parentName: aluguel.name, isIndependentIncome: true }] })
    render(<Categories workspaceId="f1" />)

    const item = await itemOf('Aluguel recebido')
    await openSubs('Aluguel recebido')
    expect(within(item).getAllByText(/não depende do seu trabalho/)).toHaveLength(2)
    expect(actionsIn(item)).toContain('Desmarcar renda independente')
    expect(actionsIn(screen.getByText('Sala').closest('li')!).filter((action) => /renda independente/.test(action))).toEqual([])
  })
})

describe('Categories: sugestões de essenciais', () => {
  it('só lê ao abrir, mostra a evidência e marca apenas a categoria confirmada', async () => {
    let marked = false
    const calls: { url: string; method: string; body?: string }[] = []
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input); const method = init?.method ?? 'GET'
      calls.push({ url, method, body: init?.body as string | undefined })
      if (url === '/auth/csrf') return Response.json({ token: 'csrf' })
      if (method === 'PUT') { marked = true; return Response.json({ ...moradia, isEssential: true }) }
      if (url.endsWith('/essential-suggestions'))
        return Response.json(marked ? [] : [{ categoryId: moradia.id, name: 'Moradia', parentName: null, monthsWithExpenses: 3, monthsAnalyzed: 3, includesSubcategories: true }])
      return Response.json([moradia, energia])
    }))
    render(<Categories workspaceId="f1" />)
    await itemOf('Moradia')
    expect(calls.some((call) => call.url.endsWith('/essential-suggestions'))).toBe(false)

    fireEvent.click(screen.getByRole('button', { name: 'Sugerir categorias essenciais' }))
    const region = await screen.findByRole('region', { name: 'Categorias essenciais sugeridas' })
    expect(region.textContent).toContain('Gasto em 3 dos últimos 3 meses fechados · inclui as subcategorias')
    expect(calls.some((call) => call.method === 'PUT')).toBe(false)

    fireEvent.click(within(region).getByRole('button', { name: 'Marcar Moradia como essencial' }))
    expect(await screen.findByText('"Moradia" marcada como essencial.')).toBeTruthy()
    expect(calls.filter((call) => call.method === 'PUT').map((call) => JSON.parse(call.body!))).toEqual([{ name: 'Moradia', isActive: true, isEssential: true }])
    expect(await screen.findByText(/Nenhuma categoria a sugerir/)).toBeTruthy()
  })
})
