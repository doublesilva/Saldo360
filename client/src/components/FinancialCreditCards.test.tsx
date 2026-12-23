import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { FinancialCreditCardsPage } from './FinancialCreditCards'
import { chooseCategory } from './categorySelectTesting'

afterEach(() => { cleanup(); vi.restoreAllMocks() })

const card = { id: 'card-1', name: 'Platinum', issuer: 'Banco', lastFourDigits: '0012', holderUserId: null, creditLimit: '10000.00', closingDay: 10, dueDay: 20, defaultPaymentAccountId: null, isArchived: false, createdAt: '2026-01-01T00:00:00Z', updatedAt: '2026-01-01T00:00:00Z', archivedAt: null }
const json = (value: unknown) => Promise.resolve(new Response(JSON.stringify(value), { status: 200, headers: { 'Content-Type': 'application/json' } }))

describe('FinancialCreditCardsPage', () => {
  it('edita o cartão preservando os campos do cadastro (sem importação nem Gmail)', async () => {
    let saved: Record<string, unknown> | null = null
    vi.stubGlobal('fetch', vi.fn((url: string, init?: RequestInit) => {
      if (url === '/auth/csrf') return json({ token: 'synthetic' })
      if (url.endsWith(`/credit-cards/${card.id}`) && init?.method === 'PUT') { saved = JSON.parse(init.body as string); return json({ ...card }) }
      if (url.includes('/credit-cards?')) return json([card])
      if (url.includes('/summary?')) return json({ cardCount: 1, totalLimit: '10000.00', invoiceTotal: '0.00', availableLimit: '10000.00', cards: [] })
      if (url.endsWith('/limit')) return json({ creditLimit: '10000.00', usedLimit: '0.00', availableLimit: '10000.00', overLimitAmount: '0.00' })
      return json([])
    }))
    render(<FinancialCreditCardsPage workspaceId="workspace" />)
    await screen.findAllByText('Platinum')
    expect(screen.queryByRole('button', { name: 'Importações' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Conciliações' })).toBeNull()
    fireEvent.click(screen.getAllByRole('button', { name: /Platinum/ })[0])
    fireEvent.click(await screen.findByRole('button', { name: 'Editar' }))
    expect(screen.queryByLabelText('Query Gmail (opcional)')).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    await waitFor(() => expect(saved).toMatchObject({ lastFourDigits: '0012', creditLimit: '10000.00' }))
  })

  it('reutiliza o formulário na fatura e recarrega os detalhes após salvar', async () => {
    let saved = false
    let invoiceReads = 0
    const invoice = () => ({ id: 'invoice', creditCardId: card.id, competence: '2030-11', cycleStartDate: '2030-10-06', closingDate: '2030-11-05', dueDate: '2030-11-10', status: 'Open', totalAmount: saved ? '50.00' : '0.00', paidAmount: '0.00', remainingAmount: saved ? '50.00' : '0.00', paymentStatus: 'Unpaid', installments: [], installmentCount: 0 })
    const changed = vi.fn()
    vi.stubGlobal('fetch', vi.fn((url: string, init?: RequestInit) => {
      if (url === '/auth/csrf') return json({ token: 'test-token' })
      if (url.endsWith('/purchases/preview')) return json({ totalAmount: '50.00', installmentCount: 1, previouslyPaidInstallments: 0, remainingAmount: '50.00', installments: [{ number: 1, amount: '50.00', competence: '2030-11', dueDate: '2030-11-10' }] })
      if (url.endsWith('/purchases') && init?.method === 'POST') { saved = true; return Promise.resolve(new Response(JSON.stringify({ id: 'created' }), { status: 201 })) }
      if (url.includes('/credit-cards?')) return json([card])
      if (url.includes('/summary?')) return json({ cardCount: 1, totalLimit: '10000.00', invoiceTotal: saved ? '50.00' : '0.00', availableLimit: saved ? '9950.00' : '10000.00', cards: [] })
      if (url.includes('/categories?')) return json([{ id: 'expense', name: 'Compras', type: 'Expense', isActive: true, createdAt: '' }])
      if (url.includes('/invoices?')) { invoiceReads++; return json([invoice()]) }
      if (url.endsWith('/limit')) return json({ creditLimit: '10000.00', usedLimit: saved ? '50.00' : '0.00', availableLimit: saved ? '9950.00' : '10000.00', overLimitAmount: '0.00' })
      return json([])
    }))
    render(<FinancialCreditCardsPage workspaceId="workspace" onChanged={changed} />)
    await screen.findAllByText('Platinum')
    fireEvent.change(screen.getByLabelText('Mês das faturas'), { target: { value: '2030-11' } })
    fireEvent.click(await screen.findByRole('button', { name: /novembro de 2030.*o valor ainda pode mudar/i }))
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar lançamento' }))
    expect((screen.getByLabelText('Primeira competência pendente (opcional para compra nova)') as HTMLInputElement).value).toBe('2030-11')
    fireEvent.change(screen.getByLabelText('Descrição'), { target: { value: 'Compra sintética' } })
    fireEvent.change(screen.getByLabelText('Valor total'), { target: { value: '50,00' } })
    chooseCategory(screen.getByLabelText('Categoria'), 'Compras')
    fireEvent.click(screen.getByRole('button', { name: 'Revisar resumo' }))
    await screen.findByRole('region', { name: 'Resumo da compra' })
    const readsBefore = invoiceReads
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar' }))
    await waitFor(() => expect(changed).toHaveBeenCalledOnce())
    await waitFor(() => expect(invoiceReads).toBeGreaterThan(readsBefore))
    await waitFor(() => expect(within(screen.getByLabelText('Resumo dos cartões')).getByText(/^R\$\s50,00$/)).toBeTruthy())
    expect(screen.queryByRole('button', { name: 'Revisar resumo' })).toBeNull()
  })

  it('não quebra a página nem inventa zeros quando o resumo falha', async () => {
    vi.stubGlobal('fetch', vi.fn((url: string) => {
      if (url.includes('/credit-cards?')) return json([card])
      if (url.endsWith('/limit')) return json({ creditLimit: '10000.00', usedLimit: '0.00', availableLimit: '10000.00', overLimitAmount: '0.00' })
      return json([])
    }))
    render(<FinancialCreditCardsPage workspaceId="workspace" />)
    await screen.findAllByText('Platinum')
    expect(await screen.findByText(/Resumo indisponível/)).toBeTruthy()
    expect(screen.queryByLabelText('Resumo dos cartões')).toBeNull()
  })

  it('lista cartões e preserva valores monetários como texto na exibição', async () => {
    vi.stubGlobal('fetch', vi.fn((url: string) => {
      if (url.includes('/summary?')) return json({ cardCount: 1, totalLimit: '10000.00', invoiceTotal: '0.00', availableLimit: '10000.00', cards: [] })
      if (url.includes('/credit-cards?')) return json([card])
      if (url.endsWith('/accounts?includeInactive=true')) return json([])
      if (url.endsWith('/categories?includeInactive=true')) return json([])
      if (url.endsWith('/invoices?from=2026-10&through=2026-10')) return json([])
      if (url.endsWith('/purchases')) return json([])
      if (url.endsWith('/limit')) return json({ creditLimit: '10000.00', usedLimit: '0.00', availableLimit: '10000.00', overLimitAmount: '0.00' })
      if (url.includes('/invoice-projection?')) return json([])
      return json([])
    }))
    render(<FinancialCreditCardsPage workspaceId="family-1" />)
    expect((await screen.findAllByText('Platinum')).length).toBeGreaterThan(0)
    await waitFor(() => expect(screen.getAllByText(/10\.000,00/).length).toBeGreaterThan(0))
    expect(screen.getAllByText(/•••• 0012/).length).toBeGreaterThan(0)
    expect(screen.getByText(/Banco · •••• 0012 · Manual/)).toBeTruthy()
    expect(screen.getAllByText('Cartões').length).toBeGreaterThan(0)
    expect((await screen.findByLabelText('Resumo dos cartões')).textContent).toContain('Faturas do mês')
    expect(Array.from(screen.getByLabelText('Resumo dos cartões').querySelectorAll('dt')).map(d => d.textContent)).toEqual(['Faturas do mês', 'Falta pagar', 'Pago', 'Limite disponível'])
  })

  it('um só controle de mês, uma só ação principal e nada consultado para o que está recolhido', async () => {
    const urls: string[] = []
    vi.stubGlobal('fetch', vi.fn((url: string) => {
      urls.push(url)
      if (url.includes('/summary?')) return json({ cardCount: 1, totalLimit: '10000.00', invoiceTotal: '0.00', availableLimit: '10000.00', periodUnlinkedTotal: '35.00', cards: [] })
      if (url.includes('/credit-cards?')) return json([card])
      if (url.endsWith('/limit')) return json({ creditLimit: '10000.00', usedLimit: '0.00', availableLimit: '10000.00', overLimitAmount: '0.00' })
      return json([])
    }))
    render(<FinancialCreditCardsPage workspaceId="family-1" />)
    await screen.findAllByText('Platinum')
    expect(screen.getAllByRole('tab').map(tab => tab.textContent)).toEqual(['Cartões', 'Resumo', 'Planejamento'])
    expect(document.querySelectorAll('.button--primary')).toHaveLength(1)
    expect(screen.queryByRole('heading', { name: 'Cartões' })).toBeNull() // o título já está na barra superior
    expect((await screen.findByText(/“Falta pagar” inclui/)).textContent?.replace(/\u00a0/g, ' ')).toContain('inclui R$ 35,00')
    expect(urls.filter(url => url.includes('/summary?'))).toHaveLength(1)
    const month = () => (screen.getByLabelText('Mês das faturas') as HTMLInputElement).value
    const current = month()
    expect(screen.queryByRole('button', { name: 'Mês atual' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Próximo mês' }))
    expect(month() > current).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: 'Mês atual' }))
    expect(month()).toBe(current)
  })

  it('notifica a família após arquivar para invalidar Agenda, Contas e Orçamentos', async () => {
    const changed = vi.fn()
    vi.stubGlobal('fetch', vi.fn((url: string, init?: RequestInit) => {
      if (init?.method === 'DELETE') return Promise.resolve(new Response(null, { status: 204 }))
      if (url.includes('/summary?')) return json({ cardCount: 1, totalLimit: '10000.00', invoiceTotal: '0.00', availableLimit: '10000.00', cards: [] })
      if (url.includes('/credit-cards?')) return json([card])
      if (url.endsWith('/accounts?includeInactive=true')) return json([])
      if (url.endsWith('/categories?includeInactive=true')) return json([])
      if (url.endsWith('/invoices?from=2026-10&through=2026-10')) return json([])
      if (url.endsWith('/purchases')) return json([])
      if (url.endsWith('/limit')) return json({ creditLimit: '10000.00', usedLimit: '0.00', availableLimit: '10000.00', overLimitAmount: '0.00' })
      if (url.includes('/invoice-projection?')) return json([])
      return json([])
    }))
    vi.stubGlobal('confirm', vi.fn(() => true))
    render(<FinancialCreditCardsPage workspaceId="family-1" onChanged={changed} />)
    await screen.findAllByText('Platinum')
    fireEvent.click(screen.getByRole('button', { name: 'Arquivar' }))
    await waitFor(() => expect(changed).toHaveBeenCalled())
  })
})

describe('FinancialCreditCardsPage — limite e situação calculados no servidor (FINUX-41 e 42)', () => {
  const invoice = { id: 'i1', creditCardId: card.id, competence: '2026-10', cycleStartDate: '2026-09-09', closingDate: '2026-10-08', dueDate: '2026-10-15', status: 'Closed', totalAmount: '300.00', paidAmount: '250.00', remainingAmount: '0.00', creditedAmount: '50.00', registeredAmount: '300.00', provisional: false, beforeImport: false, paymentStatus: 'Paid', installments: [], installmentCount: 0 }
  const open = (invoices: unknown[], limit: Record<string, unknown>, usage: Record<string, unknown> = {}) => {
    vi.stubGlobal('fetch', vi.fn((url: string) => {
      if (url.includes('/summary?')) return json({ cardCount: 1, totalLimit: '10000.00', invoiceTotal: '300.00', availableLimit: limit.availableLimit, cards: [{ cardId: card.id, ...limit, utilizationPercentage: limit.usedLimit === null ? null : '40.00', invoiceTotal: '300.00', outstandingPeriodAmount: '0.00', unlinkedKnownCount: 0, unlinkedKnownAmount: '0.00', unlinkedPeriodAmount: '0.00', knownPeriodTotal: '300.00', paidPeriodAmount: '250.00', unassignedCompetenceCount: 0, incompleteDetailsCount: 0, unlinkedObligations: [], isArchived: false, invoices, ...usage }] })
      if (url.includes('/credit-cards?')) return json([card])
      if (url.includes('/invoices?')) return json(invoices)
      if (url.endsWith('/limit')) return json(limit)
      return json([])
    }))
    render(<FinancialCreditCardsPage workspaceId="family-1" />)
  }
  const plain = (element: Element | null) => (element?.textContent ?? '').replace(/\u00a0/g, ' ')

  it('fatura quitada por estorno aparece paga, sem pendência nem botão de pagamento', async () => {
    open([invoice], { creditLimit: '10000.00', usedLimit: '4000.00', availableLimit: '6000.00', overLimitAmount: '0.00', source: 'Bank' })
    const entry = await screen.findByRole('button', { name: /Fechada pelo banco/ })
    expect(plain(entry)).toContain('Paga · falta pagar R$ 0,00')
    expect(screen.queryByText(/Paga em parte/)).toBeNull()
    expect(document.body.textContent).toContain('(informado pelo banco)')
    fireEvent.click(entry)
    expect(plain(await screen.findByText(/Abatido por estornos/))).toContain('R$ 50,00')
    expect(screen.queryByRole('button', { name: 'Registrar pagamento' })).toBeNull()
  })

  it('limite sem base aparece indisponível, nunca zero', async () => {
    open([], { creditLimit: '10000.00', usedLimit: null, availableLimit: null, overLimitAmount: '0.00', source: 'Unavailable' })
    await waitFor(() => expect(plain(screen.getByLabelText('Resumo dos cartões'))).toContain('Limite disponívelIndisponível'))
    expect(plain(document.querySelector('.credit-card-list__usage'))).toContain('Limite disponível Indisponível')
    expect(screen.queryByRole('progressbar')).toBeNull()
  })

  it('fatura aberta diz que o total é estimado e quanto já está registrado', async () => {
    open([{ ...invoice, status: 'Open', paidAmount: '0.00', creditedAmount: '0.00', remainingAmount: '300.00', registeredAmount: '120.00', provisional: true, paymentStatus: 'Unpaid' }], { creditLimit: '10000.00', usedLimit: '120.00', availableLimit: '9880.00', overLimitAmount: '0.00', source: 'Saldo360' })
    await waitFor(() => expect(plain(document.querySelector('.credit-card-list__usage'))).toContain('Fatura R$ 300,00 (estimada)'))
    fireEvent.click(await screen.findByRole('button', { name: /o valor ainda pode mudar/ }))
    expect(plain(await screen.findByText(/Itens registrados abaixo/))).toContain('R$ 120,00. O total inclui compras pendentes e estimativas')
  })
})

describe('FinancialCreditCardsPage — fatura ainda projetada (FINUX-42)', () => {
  it('mostra o valor estimado da Agenda, sem pagamento nem consulta de pagamentos', async () => {
    const invoice = { id: null, creditCardId: card.id, competence: '2026-10', cycleStartDate: '2026-10-09', closingDate: '2026-11-08', dueDate: '2026-11-15', status: 'Open', totalAmount: '300.00', paidAmount: '0.00', remainingAmount: '300.00', creditedAmount: '0.00', registeredAmount: '0.00', knownAmount: '120.00', provisional: true, beforeImport: false, paymentStatus: 'Unpaid', installments: [], installmentCount: 0 }
    const fetchMock = vi.fn((url: string) => {
      if (url.includes('/summary?')) return json({ cardCount: 1, totalLimit: '10000.00', invoiceTotal: '300.00', availableLimit: '9000.00', cards: [] })
      if (url.includes('/credit-cards?')) return json([card])
      if (url.includes('/invoices?')) return json([invoice])
      if (url.endsWith('/limit')) return json({ creditLimit: '10000.00', usedLimit: '1000.00', availableLimit: '9000.00', overLimitAmount: '0.00', source: 'Bank' })
      return json([])
    })
    vi.stubGlobal('fetch', fetchMock)
    render(<FinancialCreditCardsPage workspaceId="family-1" />)
    const entry = await screen.findByRole('button', { name: /Estimada, ainda sem registro/ })
    expect(entry.textContent?.replace(/\u00a0/g, ' ')).toContain('Projetada · falta pagar R$ 300,00')
    fireEvent.click(entry)
    expect((await screen.findByText(/ainda não foi registrada/)).textContent?.replace(/\u00a0/g, ' ')).toContain('Já conhecido: R$ 120,00')
    expect(screen.queryByRole('button', { name: 'Registrar pagamento' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Adicionar lançamento' })).toBeNull()
    expect(fetchMock.mock.calls.some(([url]) => url.includes('/payments'))).toBe(false)
  })
})

describe('FinancialCreditCardsPage — conta pagadora padrão (T09.3.3)', () => {
  const acct = (id: string, name: string, extra: Record<string, unknown> = {}) => ({ id, name, institution: null, type: 'Checking', financialScope: 'PF', responsible: null, openingBalance: null, openingBalanceDate: null, isActive: true, currency: 'BRL', createdAt: '', ...extra })
  const accounts = [acct('pf', 'Itaú PF', { isPrimary: true }), acct('pj', 'Itaú PJ', { financialScope: 'PJ' }), acct('cash', 'Dinheiro', { type: 'Cash' }), acct('old', 'Conta antiga', { isActive: false })]
  const pjCard = { ...card, name: 'Itaú Empresas Visa', defaultPaymentAccountId: 'pf', origin: 'Pluggy', scope: 'PJ' }

  it('mostra a pagadora e o escopo do cartão e só oferece conta bancária ativa, inclusive PF para cartão PJ', async () => {
    let saved: Record<string, unknown> | null = null
    vi.stubGlobal('fetch', vi.fn((url: string, init?: RequestInit) => {
      if (url === '/auth/csrf') return json({ token: 'synthetic' })
      if (url.endsWith(`/credit-cards/${card.id}`) && init?.method === 'PUT') { saved = JSON.parse(init.body as string); return json({ ...pjCard, ...saved }) }
      if (url.includes('/credit-cards?')) return json([pjCard])
      if (url.includes('/accounts?')) return json(accounts)
      if (url.includes('/summary?')) return json({ cardCount: 1, totalLimit: '10000.00', invoiceTotal: '0.00', availableLimit: '10000.00', cards: [] })
      if (url.endsWith('/limit')) return json({ creditLimit: '10000.00', usedLimit: '0.00', availableLimit: '10000.00', overLimitAmount: '0.00' })
      return json([])
    }))
    render(<FinancialCreditCardsPage workspaceId="workspace" />)
    await screen.findAllByText('Itaú Empresas Visa')
    expect(screen.getByText('Cartão PJ')).toBeTruthy()
    expect(screen.getByText(/pagadora padrão: Itaú PF \(PF\)/)).toBeTruthy()

    fireEvent.click(screen.getByRole('button', { name: 'Editar' }))
    const select = await screen.findByLabelText(/Conta bancária de pagamento padrão/) as HTMLSelectElement
    expect(Array.from(select.options).map((option) => option.textContent)).toEqual(['Selecionar depois', 'Itaú PF (PF) — principal', 'Itaú PJ (PJ)'])
    expect(select.value).toBe('pf')

    fireEvent.change(select, { target: { value: 'pj' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar' }))
    await waitFor(() => expect(saved).toMatchObject({ defaultPaymentAccountId: 'pj', creditLimit: '10000.00' }))
  })

  describe('novo cartão a partir da Pluggy', () => {
    const connection = { id: 'conn-1', label: 'Itaú', institution: 'Itaú', itemReference: 'aaaaaaaa…' }
    const available = (id: string, name: string, kind: 'Card' | 'Bank') => ({ pluggyAccountId: id, kind, displayName: name, maskedNumber: '••••2222', pluggyType: kind === 'Card' ? 'CREDIT' : 'BANK', pluggySubtype: null,
      suggestedAccountType: null, subtypeRecognized: true, balance: null, currency: 'BRL', linkedLinkId: null, linkable: true, notLinkableReason: null,
      card: kind === 'Card' ? { closingDay: 8, dueDay: 15, creditLimit: '5000.00', availableCreditLimit: '800.00', brand: 'VISA' } : null })
    const account = (id: string, name: string) => ({ id, name, type: 'Checking', financialScope: 'PF', isActive: true })

    const stub = (integration: boolean, linked: { body?: Record<string, unknown> } = {}) => vi.stubGlobal('fetch', vi.fn((url: string, init?: RequestInit) => {
      if (url === '/auth/csrf') return json({ token: 't' })
      if (url.endsWith('/pluggy-integration/status')) return Promise.resolve(new Response('{}', { status: integration ? 200 : 404 }))
      if (url.endsWith('/pluggy-integration/connections')) return json([connection])
      if (url.endsWith('/connections/conn-1/accounts')) return json([available('bank', 'Conta corrente', 'Bank'), available('card', 'Cartão Ouro', 'Card')])
      if (url.endsWith('/pluggy-integration/links') && init?.method === 'POST') { linked.body = JSON.parse(init.body as string); return Promise.resolve(new Response(JSON.stringify({ link: { id: 'l1' } }), { status: 201 })) }
      if (/\/accounts(\?|$)/.test(url)) return json([account('pf', 'Itaú PF'), account('pj', 'Itaú PJ')])
      if (url.includes('/credit-cards?')) return json([])
      if (url.includes('/summary?')) return json({ cardCount: 0, totalLimit: '0.00', invoiceTotal: '0.00', availableLimit: '0.00', cards: [] })
      return json([])
    }))

    it('sem a integração habilitada o novo cartão continua só manual', async () => {
      stub(false)
      render(<FinancialCreditCardsPage workspaceId="workspace" />)
      fireEvent.click(await screen.findByRole('button', { name: 'Novo cartão' }))
      await screen.findByRole('heading', { name: 'Novo cartão' })
      expect(screen.queryByRole('radio', { name: /Pluggy/ })).toBeNull()
    })

    it('oferece a origem Pluggy, lista só cartões, preenche os dados do banco e exige a conta pagadora', async () => {
      const linked: { body?: Record<string, unknown> } = {}
      stub(true, linked)
      render(<FinancialCreditCardsPage workspaceId="workspace" />)
      fireEvent.click(await screen.findByRole('button', { name: 'Novo cartão' }))
      fireEvent.click(await screen.findByRole('radio', { name: /Pluggy — usar um cartão/ }))

      await screen.findByRole('heading', { name: 'Novo cartão integrado (Pluggy)' })
      fireEvent.change(await screen.findByLabelText('Conexão (Item)'), { target: { value: 'conn-1' } })
      expect(await screen.findByRole('radio', { name: /Cartão Ouro/ })).toBeTruthy()
      expect(screen.queryByRole('radio', { name: /Conta corrente/ })).toBeNull()
      fireEvent.click(screen.getByRole('radio', { name: /Cartão Ouro/ }))

      expect((screen.getByLabelText('Dia de fechamento da fatura') as HTMLInputElement).value).toBe('8')
      expect((screen.getByLabelText('Dia de vencimento da fatura') as HTMLInputElement).value).toBe('15')
      expect((screen.getByLabelText('Limite de crédito (R$)') as HTMLInputElement).value).toMatch(/5\.?000/)

      fireEvent.click(screen.getByRole('button', { name: 'Confirmar e vincular' }))
      expect((await screen.findByRole('alert')).textContent).toContain('Selecione a conta pagadora')
      expect(linked.body).toBeUndefined()

      fireEvent.change(screen.getByLabelText(/Conta pagadora da fatura/), { target: { value: 'pj' } })
      fireEvent.click(screen.getByRole('button', { name: 'Confirmar e vincular' }))
      await waitFor(() => expect(linked.body).toMatchObject({ pluggyAccountId: 'card', mode: 'CreateNew', closingDay: 8, dueDay: 15, paymentAccountId: 'pj' }))
    })
  })
})
