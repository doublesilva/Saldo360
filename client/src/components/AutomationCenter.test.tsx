import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { AutomationOverview, AutomationRun, ClassificationReview, NatureSuggestion, ReviewItem } from '../api/pluggyAutomation'
import { AutomationCenter } from './AutomationCenter'
import { chooseCategory } from './categorySelectTesting'

afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.restoreAllMocks() })

const json = (value: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } }))
const text = (element: Element | null) => (element?.textContent ?? '').replace(/ /g, ' ')

const syncRun = (overrides: Partial<AutomationRun> = {}): AutomationRun => ({
  id: 's1', kind: 'Sync', trigger: 'Scheduled', state: 'Completed', startedAt: '2026-10-29T10:30:00Z', finishedAt: '2026-10-29T10:31:15Z', durationSeconds: 75,
  connectionId: 'c1', scope: 'Itaú PF', relatedRunId: null, failureCode: null, interrupted: false,
  sync: { accountsTotal: 4, accountsSynced: 4, seen: 30, created: 12, updated: 3, unchanged: 15, missing: 0, errors: 0, errorSummary: null }, categorization: null, ...overrides,
})
const catRun = (overrides: Partial<AutomationRun> = {}): AutomationRun => ({
  id: 'k1', kind: 'Categorization', trigger: 'AfterSync', state: 'CompletedWithPending', startedAt: '2026-10-29T10:31:20Z', finishedAt: '2026-10-29T10:31:50Z', durationSeconds: 30,
  connectionId: 'c1', scope: 'Itaú PF', relatedRunId: 's1', failureCode: null, interrupted: false, sync: null,
  categorization: { considered: 9, classifiedLocal: 2, classifiedAi: 5, pending: 2, skippedChanged: 0, aiItemsSent: 7, aiCalls: 1, usedAi: true, model: 'modelo-teste', aiStoppedBecause: null }, ...overrides,
})

const overview = (overrides: Partial<AutomationOverview> = {}): AutomationOverview => ({
  now: '2026-10-30T12:00:00Z',
  server: { integrationAvailable: true, importEnabled: true, schedulerEnabled: true, defaultIntervalHours: 24, windowStartHour: 0, windowEndHour: 24, timeZone: 'America/Sao_Paulo', intervalOptions: [6, 12, 24],
    ai: { enabled: true, available: true, model: 'modelo-teste', reason: null, status: 'Available', lastFailureCode: null } },
  settings: { syncPaused: false, syncIntervalHours: 24, syncIntervalIsDefault: true, categorizeAfterSync: false, categorizeConsentAt: null },
  sync: { state: 'Scheduled', connections: 2, connectionsNeedingAttention: 0, running: false, nextRunAt: '2026-10-30T10:30:00Z', lastRun: syncRun() },
  categorization: { state: 'Ready', eligible: 9, needsReview: 4, notEvaluated: 1, running: false, lastRun: catRun() },
  ...overrides,
})

const reviewItem = (overrides: Partial<ReviewItem> = {}): ReviewItem => ({
  action: 'CardPurchase', recordId: 'p1', cardId: 'card1', date: '2026-10-12', description: 'Livraria Online', amount: '80.00', categoryId: null, categoryPath: null, expenseNature: 'Undefined',
  cardName: 'Itaú Visa', accountName: null, imported: true, canChangeCategory: true, canChangeNature: true, scope: 'Esta compra (as parcelas herdam o tipo)', ...overrides,
})
const review = (items: ReviewItem[], overrides: Partial<ClassificationReview> = {}): ClassificationReview => ({
  kind: 'nature', from: '2026-10-01', to: '2026-10-31', wholeBudget: false, items, total: items.length, page: 1, pageSize: 10, unclassifiableCount: 0, ...overrides,
})

interface Api { syncMonitor?: unknown; overview?: AutomationOverview | Response | 'fail'; runs?: AutomationRun[]; review?: ClassificationReview; failPut?: boolean; natureConflict?: boolean }
function mockApi(api: Api = {}) {
  const calls: { url: string; method: string; body?: string }[] = []
  vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input); const method = init?.method ?? 'GET'
    calls.push({ url, method, body: typeof init?.body === 'string' ? init.body : undefined })
    if (url === '/auth/csrf') return json({ token: 'csrf' })
    if (url.endsWith('/pluggy-integration/automation') && method === 'GET') return api.overview === 'fail' ? json({ title: 'Falha' }, 500) : json(api.overview ?? overview())
    if (url.endsWith('/pluggy-integration/automation') && method === 'PUT') return api.failPut ? json({ title: 'Falha ao salvar' }, 500) : json({})
    if (method === 'PUT' && (url.endsWith('/category') || url.endsWith('/expense-nature'))) return json({})
    if (url.includes('/automation/runs')) { const runs = api.runs ?? [syncRun(), catRun()]; return json({ items: runs, total: runs.length, page: 1, pageSize: 10 }) }
    if (url.endsWith('/classification-review/batch') && method === 'POST') return json({ applied: 2, skippedChanged: 0 })
    if (url.includes('/classification-review/learned/') && method === 'PUT') return json(2)
    if (url.endsWith('/revoke') && method === 'POST') return json(2)
    if (url.endsWith('/classification-review/nature') && method === 'POST') return api.natureConflict ? json({ title: 'Estas despesas mudaram desde a leitura.' }, 409) : json(3)
    if (url.includes('/classification-review')) return json(api.review ?? review([reviewItem()]))
    if (url.includes('/pluggy-integration/connections')) return json([{ id: 'c1', label: 'Itaú PF', itemReference: 'item', institution: 'MeuPluggy', institutionType: null, isOpenFinance: null, state: 'Healthy', status: null, executionStatus: null, lastUpdatedAt: '2026-10-29T09:00:00Z', consentExpiresAt: null, errorCode: null, errorMessage: null, integrationError: null, createdAt: '2026-09-01T10:00:00Z' }])
    if (url.endsWith('/pluggy-integration/links')) return json([{ id: 'l1', connectionId: 'c1', kind: 'Bank', displayName: 'Itaú corrente', status: 'Active', lastSyncedAt: '2026-10-29T10:31:00Z' }, { id: 'l2', connectionId: 'c1', kind: 'Card', displayName: 'Itaú Visa', status: 'Active', lastSyncedAt: null }])
    if (url.endsWith('/pluggy-integration/sync-status') && api.syncMonitor === 'fail') return json({ title: 'Falha' }, 500)
    if (url.endsWith('/pluggy-integration/sync-status') && api.syncMonitor) return json(api.syncMonitor)
    if (url.endsWith('/pluggy-integration/sync-status')) return json({ now: '2026-10-30T12:00:00Z', auto: { enabled: true, intervalHours: 24, windowStartHour: 0, windowEndHour: 24, maxConnectionsPerRun: 5, pollIntervalMinutes: 15 }, connections: [] })
    if (url.endsWith('/categories') || url.includes('/categories?')) return json([{ id: 'cat1', name: 'Livros', type: 'Expense', isActive: true, isAvailable: true, createdAt: '2026-01-01T00:00:00Z', path: 'Livros' }])
    return json({}, 404)
  }))
  return calls
}

describe('Central de automação — Requer sua decisão', () => {
  it('tem a aba, abre pela entrada da Visão Geral e consultar a fila só faz leituras (sem sincronizar nem gravar)', async () => {
    const calls = mockApi(); render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'decisions' }} />)
    expect(await screen.findByRole('tab', { name: 'Requer sua decisão', selected: true })).toBeTruthy()
    expect(await screen.findByText('Livraria Online')).toBeTruthy()
    expect(text(screen.getByRole('alert'))).toContain('Cobertura parcial') // a fonte de movimentos importados não respondeu no cenário
    expect(calls.filter(call => call.method !== 'GET')).toEqual([])
    expect(calls.some(call => /sync|categorization\/run/.test(call.url) && !call.url.endsWith('/sync-status'))).toBe(false)
  })
})

describe('Central de automação', () => {
  it('abre nas conexões com instituição, estado, contas e cartões vinculados e diferencia cadastrada de atualizada', async () => {
    mockApi(); render(<AutomationCenter workspaceId="w" />)

    const connection = await screen.findByRole('listitem', { name: 'Conexão Itaú PF' })
    expect(within(connection).getByText('Ativa', { selector: '.tag' })).toBeTruthy()
    expect(text(within(connection).getByText('Cadastrada em').nextElementSibling)).toBe('01/09/2026')
    expect(text(within(connection).getByText('Última atualização pela instituição').nextElementSibling)).toBe('29/10/2026')
    const links = within(within(connection).getByRole('list', { name: 'Contas e cartões de Itaú PF' })).getAllByRole('listitem')
    expect(links.map(item => text(item))).toEqual([expect.stringContaining('Itaú corrente'), expect.stringContaining('Itaú Visa')])
    expect(text(links[1])).toContain('ainda não sincronizada')
    expect(screen.getByRole('form', { name: 'Cadastrar Item da Pluggy' })).toBeTruthy() // um único formulário de cadastro
    expect(screen.queryByText('Desconectar')).toBeNull() // sem ação inventada: o encerramento é no Meu Pluggy
    expect(screen.getByText(/Para encerrar uma conexão, use o Meu Pluggy/)).toBeTruthy()
  })

  it('mostra que a integração está indisponível, sem consultar nada', async () => {
    const calls = mockApi({ overview: overview({ server: { ...overview().server, integrationAvailable: false } }) })
    render(<AutomationCenter workspaceId="w" />)
    expect(await screen.findByText(/não está disponível neste ambiente/)).toBeTruthy()
    expect(calls.some(call => call.url.includes('/links'))).toBe(false)
  })

  it('mostra carregamento e erro com nova tentativa', async () => {
    mockApi({ overview: 'fail' })
    render(<AutomationCenter workspaceId="w" />)
    expect(screen.getByText('Carregando a central de automação…')).toBeTruthy()
    expect(await screen.findByRole('alert')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Tentar novamente' })).toBeTruthy()
  })

  it('o cartão de sincronização mostra estado, frequência, próxima execução real e última execução, e pausa só as agendadas', async () => {
    const calls = mockApi(); render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))

    const card = await screen.findByRole('region', { name: 'Sincronização bancária' })
    expect(within(card).getByText('Ativa', { selector: '.tag' })).toBeTruthy()
    expect(text(within(card).getByText('Frequência').nextElementSibling)).toBe('a cada 24 h (padrão do sistema)')
    expect(text(within(card).getByText('Próxima execução').nextElementSibling)).toBe('30/10/2026 07:30')
    expect(text(within(card).getByLabelText('Última execução'))).toContain('Concluída')
    expect(text(within(card).getByLabelText('Última execução'))).toContain('Lidas 30 · novas 12 · atualizadas 3 · sem mudança 15')
    expect(within(card).getByText(/não interrompe uma sincronização já iniciada e não impede "Sincronizar agora"/)).toBeTruthy()

    fireEvent.click(within(card).getByRole('button', { name: 'Pausar execuções agendadas' }))
    await waitFor(() => expect(calls.some(call => call.method === 'PUT' && call.body === JSON.stringify({ syncPaused: true }))).toBe(true))
    expect(await screen.findByText(/Uma sincronização que já começou termina normalmente/)).toBeTruthy()
  })

  it('só oferece os intervalos que o servidor executa e salva a escolha', async () => {
    const calls = mockApi(); render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))
    const select = await screen.findByLabelText('Intervalo entre sincronizações') as HTMLSelectElement
    expect([...select.options].map(option => option.value)).toEqual(['6', '12', '24'])
    // Alterar sem salvar não muda o intervalo em vigor nem chama a API.
    fireEvent.change(select, { target: { value: '12' } })
    expect(await screen.findByText(/Alteração ainda não salva · em vigor: a cada 24 h/)).toBeTruthy()
    expect(calls.some(call => call.method === 'PUT')).toBe(false)
    fireEvent.click(screen.getByRole('button', { name: 'Salvar intervalo' }))
    await waitFor(() => expect(calls.some(call => call.method === 'PUT' && call.body === JSON.stringify({ syncIntervalHours: 12 }))).toBe(true))
  })

  it('falha ao salvar o intervalo preserva o valor confirmado e a edição pendente', async () => {
    const calls = mockApi({ failPut: true }); render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))
    const select = await screen.findByLabelText('Intervalo entre sincronizações') as HTMLSelectElement
    fireEvent.change(select, { target: { value: '6' } })
    fireEvent.click(await screen.findByRole('button', { name: 'Salvar intervalo' }))
    await waitFor(() => expect(calls.some(call => call.method === 'PUT')).toBe(true))
    expect(await screen.findByRole('alert')).toBeTruthy()
    expect((screen.getByLabelText('Intervalo entre sincronizações') as HTMLSelectElement).value).toBe('6')
    expect(screen.getByText(/Alteração ainda não salva · em vigor: a cada 24 h/)).toBeTruthy()
  })

  it('sem agendador no servidor, pausado ou sem conexão, não inventa uma próxima execução', async () => {
    const base = overview()
    mockApi({ overview: overview({ server: { ...base.server, schedulerEnabled: false }, sync: { ...base.sync, state: 'SchedulerOff', nextRunAt: null } }) })
    render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))
    const card = await screen.findByRole('region', { name: 'Sincronização bancária' })
    expect(text(within(card).getByText('Próxima execução').nextElementSibling)).toContain('o agendamento está desligado no servidor')
    expect(within(card).getByText('Agendamento desligado no servidor', { selector: '.tag' })).toBeTruthy()
  })

  it('execução pausada explica por que não há próxima execução e oferece retomar', async () => {
    const base = overview()
    mockApi({ overview: overview({ settings: { ...base.settings, syncPaused: true }, sync: { ...base.sync, state: 'Paused', nextRunAt: null } }) })
    render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))
    const card = await screen.findByRole('region', { name: 'Sincronização bancária' })
    expect(text(within(card).getByText('Próxima execução').nextElementSibling)).toContain('pausadas')
    expect(within(card).getByRole('button', { name: 'Retomar execuções agendadas' })).toBeTruthy()
  })

  it('categorização: ligar após a sincronização exige confirmação explícita; cancelar não grava', async () => {
    const calls = mockApi(); render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))
    const card = await screen.findByRole('region', { name: 'Categorização com IA' })
    expect(text(within(card).getByText('Lançamentos elegíveis (orçamento inteiro)').nextElementSibling)).toBe('9')
    expect(text(within(card).getByText('Após cada sincronização').nextElementSibling)).toBe('Desligada')
    const checkbox = within(card).getByRole('checkbox', { name: /Categorizar com IA após cada sincronização/ })

    vi.spyOn(window, 'confirm').mockReturnValueOnce(false)
    fireEvent.click(checkbox)
    expect(calls.some(call => call.method === 'PUT')).toBe(false)

    vi.spyOn(window, 'confirm').mockReturnValueOnce(true)
    fireEvent.click(checkbox)
    await waitFor(() => expect(calls.some(call => call.method === 'PUT' && call.body === JSON.stringify({ categorizeAfterSync: true, confirmExternal: true }))).toBe(true))
  })

  it('categorizar agora: com IA só depois da confirmação; sem IA roda direto', async () => {
    const calls = mockApi(); render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))
    const card = await screen.findByRole('region', { name: 'Categorização com IA' })
    const runs = () => calls.filter(call => call.method === 'POST' && call.url.endsWith('/categorization/run')).map(call => call.body)

    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true)
    fireEvent.click(within(card).getByRole('button', { name: 'Categorizar com IA…' }))
    expect(confirm.mock.calls[0][0]).toMatch(/CPF\/CNPJ/)
    expect(runs()).toEqual([])

    fireEvent.click(within(card).getByRole('button', { name: 'Categorizar com IA…' }))
    await waitFor(() => expect(runs()).toEqual([JSON.stringify({ useAi: true, confirmExternal: true })]))
    await waitFor(() => expect((within(card).getByRole('button', { name: 'Categorizar sem IA' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(within(card).getByRole('button', { name: 'Categorizar sem IA' }))
    await waitFor(() => expect(runs()[1]).toBe(JSON.stringify({ useAi: false, confirmExternal: false })))
    expect(confirm).toHaveBeenCalledTimes(2)
  })

  it('com o agente de IA indisponível, diz por quê, desabilita a IA e mantém a categorização local', async () => {
    const base = overview()
    mockApi({ overview: overview({ server: { ...base.server, ai: { enabled: false, available: false, model: null, reason: 'AiNotConfigured', status: 'NotConfigured', lastFailureCode: null } }, categorization: { ...base.categorization, state: 'AiUnavailable' } }) })
    render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))
    const card = await screen.findByRole('region', { name: 'Categorização com IA' })
    expect(within(card).getByText('Agente indisponível', { selector: '.tag' })).toBeTruthy()
    expect(within(card).getByText(/O agente de IA não está configurado neste ambiente/)).toBeTruthy()
    expect((within(card).getByRole('button', { name: 'Categorizar com IA…' }) as HTMLButtonElement).disabled).toBe(true)
    expect((within(card).getByRole('checkbox') as HTMLInputElement).disabled).toBe(true)
    expect((within(card).getByRole('button', { name: 'Categorizar sem IA' }) as HTMLButtonElement).disabled).toBe(false)
  })

  it('com erro temporário do provedor, avisa, mantém a IA habilitada para nova tentativa e não bloqueia a categorização local', async () => {
    const base = overview()
    mockApi({ overview: overview({ server: { ...base.server, ai: { enabled: true, available: true, model: 'modelo-teste', reason: 'AiTemporaryError', status: 'TemporaryError', lastFailureCode: 'ProviderRateLimited' } } }) })
    render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Automações' }))
    const card = await screen.findByRole('region', { name: 'Categorização com IA' })
    expect(within(card).getByText('Agente com erro temporário', { selector: '.tag' })).toBeTruthy()
    expect(within(card).getByText(/parou por uma falha do provedor/)).toBeTruthy()
    expect((within(card).getByRole('button', { name: 'Categorizar com IA…' }) as HTMLButtonElement).disabled).toBe(false)
    expect((within(card).getByRole('button', { name: 'Categorizar sem IA' }) as HTMLButtonElement).disabled).toBe(false)
  })

  it('o histórico lista as duas automações separadas, sem somar contagens, e filtra por resultado', async () => {
    const calls = mockApi(); render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Histórico' }))

    const items = await screen.findAllByRole('listitem', { name: undefined })
    const sync = items.find(item => text(item).includes('Sincronização bancária'))!
    const categorization = items.find(item => text(item).includes('Categorização com IA'))!
    expect(text(sync)).toContain('Lidas 30 · novas 12')
    expect(text(sync)).not.toContain('pendentes')
    expect(text(categorization)).toContain('Elegíveis 9 · classificadas sem IA 2 · pela IA 5 · pendentes 2')
    expect(text(categorization)).toContain('Concluída com pendências')
    expect(text(categorization)).toContain('Após a sincronização')

    fireEvent.change(screen.getByLabelText('Resultado'), { target: { value: 'Failed' } })
    await waitFor(() => expect(calls.some(call => call.url.includes('state=Failed'))).toBe(true))
    fireEvent.change(screen.getByRole('combobox', { name: 'Automação' }), { target: { value: 'Sync' } })
    await waitFor(() => expect(calls.some(call => call.url.includes('kind=Sync') && call.url.includes('state=Failed'))).toBe(true))
  })

  it('execução interrompida aparece como falha com o motivo em frase, sem término inventado', async () => {
    mockApi({ runs: [catRun({ state: 'Failed', interrupted: true, finishedAt: null, durationSeconds: null, failureCode: 'Interrupted', categorization: null })] })
    render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Histórico' }))
    expect(await screen.findByText(/A execução foi interrompida \(o servidor parou ou reiniciou\)/)).toBeTruthy()
    expect(screen.getByText('Falhou', { selector: '.tag' })).toBeTruthy()
    expect(screen.getByText('Não registrado')).toBeTruthy()
  })

  it('histórico vazio explica que as execuções aparecem quando acontecerem; período invertido é recusado na tela', async () => {
    const calls = mockApi({ runs: [] }); render(<AutomationCenter workspaceId="w" />)
    fireEvent.click(await screen.findByRole('tab', { name: 'Histórico' }))
    expect(await screen.findByText(/Nenhuma execução registrada ainda/)).toBeTruthy()
    fireEvent.change(screen.getByLabelText('De'), { target: { value: '2026-10-20' } })
    fireEvent.change(screen.getByLabelText('Até'), { target: { value: '2026-10-10' } })
    expect(await screen.findByText('O início do período não pode ser posterior ao fim.')).toBeTruthy()
    expect(calls.filter(call => call.url.includes('from=2026-10-20') && call.url.includes('to=2026-10-10'))).toHaveLength(0)
  })

  it('a revisão inclui a compra de cartão importada, mostra o alcance e salva categoria e tipo só desta compra', async () => {
    const calls = mockApi({ review: review([reviewItem()], { unclassifiableCount: 2 }) })
    render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'nature', from: '2026-10-01', to: '2026-10-31' } }} />)

    const item = (await screen.findByText('Livraria Online')).closest('li')!
    expect(text(item)).toContain('Cartão Itaú Visa')
    expect(text(item)).toContain('importado do banco')
    expect(text(item)).toContain('Alcance: Esta compra (as parcelas herdam o tipo)')
    expect(screen.getByText(/2 despesa\(s\) do período \(encargos e estornos de fatura/)).toBeTruthy()
    expect(screen.getByText(/Período de 01\/10\/2026 a 31\/10\/2026: 1 despesa\(s\)/)).toBeTruthy()

    fireEvent.change(within(item).getByLabelText('Tipo de despesa'), { target: { value: 'Variable' } })
    chooseCategory(within(item).getByLabelText('Categoria'), 'Livros')
    fireEvent.click(within(item).getByRole('button', { name: 'Salvar classificação' }))

    await waitFor(() => expect(calls.some(call => call.method === 'PUT' && call.url.endsWith('/credit-cards/card1/purchases/p1/category') && call.body === JSON.stringify({ categoryId: 'cat1' }))).toBe(true))
    await waitFor(() => expect(calls.some(call => call.method === 'PUT' && call.url.endsWith('/credit-cards/card1/purchases/p1/expense-nature'))).toBe(true))
    expect(await screen.findByText('Classificação de "Livraria Online" salva.')).toBeTruthy()
  })

  it('consulta grupos de categorias por conta e impacto sem aplicar classificação', async () => {
    const calls = mockApi({ review: review([reviewItem()], {
      kind: 'category', wholeBudget: true,
      groups: [{ accountLinkId: 'bank', accountLabel: 'Conta PF', description: 'Café Central', reason: 'Sem evidência', isIncome: false, count: 2, amount: '11.00', postingIds: ['p1', 'p2'], canLearnMerchant: true,
        samples: [{ date: '2026-10-01', description: 'Café Central', amount: '2.50' }] }],
    }) })
    render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'category' } }} />)
    fireEvent.click(await screen.findByText('Grupos de movimentos semelhantes'))
    const group = screen.getByText('Café Central').closest('li')!
    expect(text(group)).toContain('2 saídas')
    expect(text(group)).toMatch(/R\$\s11,00/)
    expect(text(group)).toContain('Conta PF')
    expect(text(group)).toContain('Sem categoria segura')
    fireEvent.click(within(group).getByText('Ver amostras do grupo'))
    expect(text(group)).toMatch(/01\/10\/2026.*R\$\s2,50/)
    expect(calls.filter(call => call.method === 'POST')).toHaveLength(0)
    fireEvent.click(within(group).getByRole('button', { name: 'Revisar este grupo' }))
    const category = screen.getByLabelText('Categoria do grupo')
    await waitFor(() => expect((category as HTMLInputElement).disabled).toBe(false))
    chooseCategory(category, 'Livros')
    const learn = screen.getByRole('checkbox', { name: 'Usar esta categoria nos próximos movimentos iguais desta conta ou cartão' }) as HTMLInputElement
    expect(learn.checked).toBe(false)
    fireEvent.click(learn)
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar classificação em lote' }))
    expect(await screen.findByText('Categoria aplicada a 2 movimento(s).')).toBeTruthy()
    const saved = calls.find(call => call.url.endsWith('/classification-review/batch') && call.method === 'POST')
    expect(JSON.parse(saved!.body!)).toEqual({ postingIds: ['p1', 'p2'], categoryId: 'cat1', previewAmount: '11.00', learnMerchant: true })
  })

  it('no grupo por loja, o usuário tira movimentos do lote e só os marcados são gravados, com o total recalculado', async () => {
    const calls = mockApi({ review: review([reviewItem()], {
      kind: 'category', wholeBudget: true,
      groups: [{ accountLinkId: 'card', accountLabel: 'Cartão PF', description: 'Amazon', reason: null, isIncome: false, count: 3, amount: '60.30', postingIds: ['p1', 'p2', 'p3'], canLearnMerchant: false,
        items: [
          { postingId: 'p1', date: '2026-10-03', description: 'AMAZON BR A', amount: '10.10', bankHint: 'Livros e papelaria' },
          { postingId: 'p2', date: '2026-10-02', description: 'AMAZON BR B', amount: '20.20', bankHint: null },
          { postingId: 'p3', date: '2026-10-01', description: 'AMAZON BR C', amount: '30.00', bankHint: null },
        ] }],
    }) })
    render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'category' } }} />)
    fireEvent.click(await screen.findByText('Grupos de movimentos semelhantes'))
    fireEvent.click(screen.getByRole('button', { name: 'Revisar este grupo' }))
    const batch = screen.getByLabelText('Prévia da classificação em lote')
    expect(text(batch)).toMatch(/3 de 3 movimentos · R\$\s60,30/)
    expect(text(batch)).toContain('o banco indica: Livros e papelaria')
    expect(within(batch).queryByRole('checkbox', { name: /próximos movimentos iguais/ })).toBeNull()
    const category = within(batch).getByLabelText('Categoria do grupo')
    await waitFor(() => expect((category as HTMLInputElement).disabled).toBe(false))
    chooseCategory(category, 'Livros')
    const confirm = within(batch).getByRole('button', { name: 'Confirmar classificação em lote' }) as HTMLButtonElement

    fireEvent.click(within(batch).getByRole('button', { name: 'Desmarcar todos' }))
    expect(confirm.disabled).toBe(true)
    fireEvent.click(within(batch).getByRole('button', { name: 'Marcar todos' }))
    fireEvent.click(within(batch).getByRole('checkbox', { name: /AMAZON BR C/ }))
    expect(text(batch)).toMatch(/2 de 3 movimentos · R\$\s30,30/)
    fireEvent.click(confirm)

    await waitFor(() => expect(calls.some(call => call.url.endsWith('/classification-review/batch'))).toBe(true))
    expect(JSON.parse(calls.find(call => call.url.endsWith('/classification-review/batch'))!.body!)).toEqual({ postingIds: ['p1', 'p2'], categoryId: 'cat1', previewAmount: '30.30' })
  })

  it('preenche a categoria sugerida no grupo e no item, e só grava depois da confirmação', async () => {
    const calls = mockApi({ review: review([reviewItem({ suggestedCategoryId: 'cat1' })], {
      kind: 'category', wholeBudget: true,
      groups: [{ accountLinkId: 'bank', accountLabel: 'Conta PF', description: 'Café Central', reason: null, isIncome: false, count: 2, amount: '11.00', postingIds: ['p1', 'p2'], canLearnMerchant: true, suggestedCategoryId: 'cat1' }],
    }) })
    render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'category' } }} />)
    const item = (await screen.findByText(/Categoria sugerida pelas suas escolhas/)).closest('li')!
    await waitFor(() => expect((within(item).getByLabelText('Categoria') as HTMLInputElement).value).toBe('Livros'))
    fireEvent.click(screen.getByText('Grupos de movimentos semelhantes'))
    fireEvent.click(screen.getByRole('button', { name: 'Revisar este grupo' }))
    expect((screen.getByLabelText('Categoria do grupo') as HTMLInputElement).value).toBe('Livros')
    expect(screen.getByText(/Sugerida pelas suas escolhas anteriores/)).toBeTruthy()
    expect((screen.getByRole('checkbox', { name: /próximos movimentos iguais/ }) as HTMLInputElement).checked).toBe(false)
    expect(calls.filter(call => call.method !== 'GET' && !call.url.endsWith('/auth/csrf'))).toHaveLength(0)
    fireEvent.click(within(item).getByRole('button', { name: 'Salvar classificação' }))
    await waitFor(() => expect(calls.some(call => call.method === 'PUT' && call.url.endsWith('/category') && call.body === JSON.stringify({ categoryId: 'cat1' }))).toBe(true))
  })

  it('a lista de categorias aprendidas separa o que foi ensinado do que veio das escolhas', async () => {
    mockApi({ review: review([], { kind: 'category', wholeBudget: true, learnedMerchantRules: [
      { postingId: 'r1', merchantName: 'Café Central', description: 'Café Central', accountLabel: 'Conta PF', categoryId: 'cat1', taught: true, matching: 1, total: 1 },
      { postingId: 'r2', merchantName: 'Mercearia', description: 'Mercearia', accountLabel: 'Conta PF', categoryId: 'cat1', taught: false, matching: 9, total: 10 },
    ] }) })
    render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'category' } }} />)
    fireEvent.click(await screen.findByText('Categorias aprendidas'))
    expect(text(screen.getByText('Café Central').closest('li')!)).toContain('Ensinada por você')
    expect(text(screen.getByText('Mercearia').closest('li')!)).toContain('Aprendida das suas escolhas: 9 de 10 movimentos iguais')
  })

  it('desativa uma categoria aprendida após confirmação e preserva as categorias gravadas', async () => {
    const calls = mockApi({ review: review([], { kind: 'category', wholeBudget: true,
      learnedMerchantRules: [{ postingId: 'rule1', merchantName: 'Café Central', description: 'CAFÉ', accountLabel: 'Cartão PF', categoryId: 'cat1' }],
    }) })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true)
    try {
      render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'category' } }} />)
      fireEvent.click(await screen.findByText('Categorias aprendidas'))
      const button = screen.getByRole('button', { name: 'Desativar aprendizado' })
      fireEvent.click(button)
      expect(calls.filter(call => call.method === 'POST')).toHaveLength(0)
      fireEvent.click(button)
      expect(await screen.findByText('Aprendizado desativado. As categorias já gravadas foram preservadas.')).toBeTruthy()
      expect(calls.filter(call => call.url.endsWith('/learned/rule1/revoke') && call.method === 'POST')).toHaveLength(1)
    } finally { confirm.mockRestore() }
  })

  it('edita só a categoria usada nas próximas classificações', async () => {
    const calls = mockApi({ review: review([], { kind: 'category', wholeBudget: true,
      learnedMerchantRules: [{ postingId: 'rule1', merchantName: 'Livraria', description: 'LIVRARIA', accountLabel: 'Cartão PF', categoryId: 'old' }],
    }) })
    render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'category' } }} />)
    fireEvent.click(await screen.findByText('Categorias aprendidas'))
    const edit = screen.getByRole('button', { name: 'Editar regra' }) as HTMLButtonElement
    await waitFor(() => expect(edit.disabled).toBe(false))
    fireEvent.click(edit)
    chooseCategory(screen.getByLabelText('Nova categoria da regra'), 'Livros')
    fireEvent.click(screen.getByRole('button', { name: 'Salvar categoria da regra' }))
    expect(await screen.findByText('Categoria aprendida atualizada para as próximas classificações.')).toBeTruthy()
    expect(JSON.parse(calls.find(call => call.method === 'PUT' && call.url.endsWith('/learned/rule1'))!.body!)).toEqual({ categoryId: 'cat1' })
  })

  it('previsão e lista por categoria: previsão é editada na origem, e a lista sem categoria diz que vale para o orçamento inteiro', async () => {
    mockApi({ review: review([reviewItem({ action: 'Planned', cardId: null, canChangeCategory: false, canChangeNature: false, description: 'Aluguel previsto', scope: 'Esta previsão (editada em Previsões)', cardName: null, accountName: 'Conta A' })]) })
    const view = render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'nature' } }} />)
    const item = (await screen.findByText('Aluguel previsto')).closest('li')!
    expect(text(item)).toContain('editada na tela de origem')
    expect(within(item).queryByRole('button', { name: 'Salvar classificação' })).toBeNull()
    view.unmount()

    mockApi({ review: review([reviewItem({ description: 'Loja Zeta' })], { kind: 'category', wholeBudget: true, from: null, to: null }) })
    render(<AutomationCenter workspaceId="w" entry={{ key: 2, tab: 'automations', review: { kind: 'category' } }} />)
    expect(await screen.findByText(/Orçamento inteiro \(sem recorte de mês\): 1 registro\(s\) importado\(s\) sem categoria segura\./)).toBeTruthy()
  })

  it('lista de revisão vazia explica que nada precisa de classificação', async () => {
    mockApi({ review: review([]) })
    render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'nature' } }} />)
    expect(await screen.findByText('Nenhuma despesa classificável sem tipo neste período.')).toBeTruthy()
  })

  it('falha ao salvar a classificação mostra a mensagem do servidor na própria linha', async () => {
    const calls: string[] = []
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input); calls.push(`${init?.method ?? 'GET'} ${url}`)
      if (url === '/auth/csrf') return json({ token: 'csrf' })
      if (url.endsWith('/pluggy-integration/automation')) return json(overview())
      if (url.includes('/classification-review')) return json(review([reviewItem()]))
      if (url.includes('/categories')) return json([{ id: 'cat1', name: 'Livros', type: 'Expense', isActive: true, isAvailable: true, createdAt: '2026-01-01T00:00:00Z', path: 'Livros' }])
      if (url.endsWith('/category')) return json({ title: 'A compra pertence a uma fatura oficial fechada: a categoria não pode ser alterada.' }, 409)
      return json({}, 404)
    }))
    render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations', review: { kind: 'nature' } }} />)
    const item = (await screen.findByText('Livraria Online')).closest('li')!
    chooseCategory(await within(item).findByLabelText('Categoria'), 'Livros')
    fireEvent.click(within(item).getByRole('button', { name: 'Salvar classificação' }))
    expect((await within(item).findByRole('alert')).textContent).toContain('fatura oficial fechada')
  })
})

describe('Central de automação — saúde por conexão', () => {
  const syncConnectionView = (id: string, label: string, status: string, health: Record<string, unknown>) => ({
    connectionId: id, label, institution: 'MeuPluggy', integratedAccounts: 1, status, lastAttemptAt: '2026-10-29T10:31:00Z', lastSuccessAt: health.lastSuccessAt ?? null, nextAttemptAt: null, lastTrigger: 'Scheduled',
    lastDurationSeconds: 5, lastCreated: 0, lastUpdated: 0, lastError: null, consecutiveFailures: 0, consentExpiresAt: null, consentExpiringSoon: false, sourceUpdatedAt: null, recentRuns: [], health,
  })
  const monitor = (connections: ReturnType<typeof syncConnectionView>[], enabled = true) => ({ now: '2026-10-30T12:00:00Z', auto: { enabled, intervalHours: 24, windowStartHour: 0, windowEndHour: 24, maxConnectionsPerRun: 5, pollIntervalMinutes: 15 }, connections })
  const ok = syncConnectionView('c1', 'Banco A', 'Completed', { state: 'UpToDate', reason: null, lastSuccessAt: '2026-10-29T10:31:00Z', overdueSince: null })
  const blocked = syncConnectionView('c2', 'Banco B', 'ConsentExpired', { state: 'Blocked', reason: 'ConsentExpired', lastSuccessAt: '2026-10-20T10:31:00Z', overdueSince: null })

  it('mostra estado, última importação, motivo e próximo passo por conexão, e leva o foco ao título da conexão afetada', async () => {
    mockApi({ syncMonitor: monitor([ok, blocked]) }); render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'connections', connectionIds: ['c2'] }} />)
    const second = await screen.findByRole('listitem', { name: 'Sincronização de Banco B' })
    const first = screen.getByRole('listitem', { name: 'Sincronização de Banco A' })
    expect(text(first.querySelector('.pluggy-sync__health'))).toContain('Em dia'); expect(text(first.querySelector('.pluggy-sync__health'))).not.toContain('Próximo passo')
    const health = text(second.querySelector('.pluggy-sync__health'))
    expect(health).toContain('Bloqueada · A autorização do banco expirou'); expect(health).toContain('Última importação bem-sucedida: 20/10/2026'); expect(health).toContain('Próximo passo: Renove a autorização no Meu Pluggy.')
    expect(second.getAttribute('aria-current')).toBe('true'); expect(first.getAttribute('aria-current')).toBeNull()
    await waitFor(() => expect(document.activeElement).toBe(within(second).getByRole('heading', { name: 'Banco B' })))
  })

  it('primeira importação pendente e automação desativada aparecem com estado próprio, sem inventar data', async () => {
    const first = syncConnectionView('c1', 'Banco A', 'NeverSynced', { state: 'AwaitingFirstImport', reason: 'NoImportYet', lastSuccessAt: null, overdueSince: null })
    const off = syncConnectionView('c2', 'Banco B', 'Completed', { state: 'AutomationDisabled', reason: 'AutomationOff', lastSuccessAt: '2026-09-01T10:00:00Z', overdueSince: null })
    mockApi({ syncMonitor: monitor([first, off], false) }); render(<AutomationCenter workspaceId="w" />)
    const a = text((await screen.findByRole('listitem', { name: 'Sincronização de Banco A' })).querySelector('.pluggy-sync__health'))
    const b = text(screen.getByRole('listitem', { name: 'Sincronização de Banco B' }).querySelector('.pluggy-sync__health'))
    expect(a).toContain('Aguardando primeira importação · Nenhuma importação foi concluída ainda.'); expect(a).toContain('Última importação bem-sucedida: nenhuma ainda')
    expect(b).toContain('Automação desativada · A sincronização automática está desligada neste ambiente.'); expect(b).not.toContain('Atrasada'); expect(b).not.toContain('desatualizados')
  })

  it('atrasada mostra o impacto confirmado; falha de consulta tem estado próprio e "Tentar novamente" refaz só a leitura', async () => {
    const late = syncConnectionView('c1', 'Banco A', 'Completed', { state: 'Delayed', reason: 'ImportOverdue', lastSuccessAt: '2026-10-25T10:00:00Z', overdueSince: '2026-10-26T22:00:00Z' })
    const calls = mockApi({ syncMonitor: 'fail' }); render(<AutomationCenter workspaceId="w" />)
    expect(await screen.findByText('Não foi possível consultar a saúde da automação.')).toBeTruthy()
    const syncCalls = () => calls.filter(call => call.url.endsWith('/sync-status')).length
    const before = syncCalls()
    fireEvent.click(within(screen.getByLabelText('Sincronização por conexão')).getByRole('button', { name: 'Tentar novamente' }))
    await waitFor(() => expect(syncCalls()).toBeGreaterThan(before))
    expect(calls.filter(call => call.method !== 'GET')).toEqual([])
    cleanup(); mockApi({ syncMonitor: monitor([late]) }); render(<AutomationCenter workspaceId="w" />)
    const health = text((await screen.findByRole('listitem', { name: 'Sincronização de Banco A' })).querySelector('.pluggy-sync__health'))
    expect(health).toContain('Atrasada · A importação esperada até'); expect(health).toContain('Os movimentos das contas desta conexão podem estar desatualizados.')
  })
})

describe('Central de automação — sugestões de tipo', () => {
  const energy: NatureSuggestion = {
    description: 'Conta de energia', accountName: 'Itaú corrente', cardName: null, nature: 'Fixed', basis: 'MonthlyRepetition', occurrences: 3, months: 3, minAmount: '90.00', maxAmount: '150.00', amount: '360.00',
    records: [{ recordId: 't3', date: '2026-10-10', description: 'Conta de energia', amount: '120.00' }, { recordId: 't2', date: '2026-09-10', description: 'Conta de energia', amount: '150.00' }, { recordId: 't1', date: '2026-08-10', description: 'Conta de energia', amount: '90.00' }],
  }
  const open = () => render(<AutomationCenter workspaceId="w" entry={{ key: 1, tab: 'automations' }} />)

  it('mostra a evidência e o que muda, e só grava quando a pessoa confirma', async () => {
    const calls = mockApi({ review: review([reviewItem()], { natureSuggestions: [energy] }) }); open()
    const section = await screen.findByRole('region', { name: 'Sugestões de tipo' })
    expect(text(section).replace(/\s/g, ' ')).toContain('Cobrada uma vez por mês em 3 meses, de R$ 90,00 a R$ 150,00.')
    expect(text(section).replace(/\s/g, ' ')).toContain('Ver as 3 despesas que mudam · R$ 360,00')
    expect(calls.filter(call => call.method !== 'GET')).toEqual([])

    fireEvent.click(within(section).getByRole('button', { name: 'Confirmar Conta de energia como Fixa' }))
    const saved = await screen.findByText('Conta de energia: 3 despesas classificadas como Fixa.')
    await waitFor(() => expect(document.activeElement).toBe(saved)) // o botão sumiu: o foco não volta ao início da página
    const writes = calls.filter(call => call.method === 'POST' && call.url.endsWith('/classification-review/nature'))
    expect(writes.map(call => JSON.parse(call.body!))).toEqual([{ recordIds: ['t3', 't2', 't1'], expenseNature: 'Fixed', from: '2026-10-01', to: '2026-10-31' }])
  })

  it('explica a sugestão que vem das escolhas anteriores e mostra o conflito sem dizer que salvou', async () => {
    mockApi({ review: review([reviewItem()], { natureSuggestions: [{ ...energy, basis: 'ConfirmedHistory', occurrences: 1 }] }), natureConflict: true }); open()
    const section = await screen.findByRole('region', { name: 'Sugestões de tipo' })
    expect(text(section).replace(/\s/g, ' ')).toContain('Você já classificou 1 despesa igual como Fixa.')
    fireEvent.click(within(section).getByRole('button', { name: 'Confirmar Conta de energia como Fixa' }))
    expect(await within(section).findByRole('alert')).toBeTruthy()
    expect(screen.queryByText(/classificadas como/)).toBeNull()
  })
})
