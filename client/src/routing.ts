// Rotas do shell autenticado, sem biblioteca: a seção vai no caminho e os filtros essenciais em parâmetros de consulta.
// Nada financeiro (nome, saldo, valor) vai na URL: só seção, competência (AAAA-MM), identificador de conta já aceito pela aplicação e tipo de evento.
// A API continua responsável por autorizar e resolver o escopo; aqui só se valida o formato e se descarta o que não for reconhecido.

export const sectionPaths = {
  overview: '/', transactions: '/lancamentos', accounts: '/contas', cards: '/cartoes', budgets: '/orcamento', calendar: '/agenda', goals: '/objetivos', planning: '/planejamento',
  categories: '/categorias', recurrences: '/compromissos', planned: '/compromissos', transfers: '/transferencias', debts: '/compromissos', settings: '/configuracoes', automation: '/automacao',
} as const

export type RouteSection = keyof typeof sectionPaths

/** Previsões, Recorrências e Dívidas são abas de uma página só, Compromissos (FINUX-57): a aba vai no parâmetro "aba", sempre primeiro. */
export const commitmentTabParams = { planned: 'previsoes', recurrences: 'recorrencias', debts: 'dividas' } as const
export type CommitmentSection = keyof typeof commitmentTabParams
export const isCommitmentSection = (section: RouteSection): section is CommitmentSection => section in commitmentTabParams
const COMMITMENTS_PATH = '/compromissos'

const sectionByPath = new Map<string, RouteSection>((Object.entries(sectionPaths) as [RouteSection, string][]).filter(([section]) => !isCommitmentSection(section)).map(([section, path]) => [path, section] as const))
/** Endereços antigos, mantidos para links salvos: abrem a tela de hoje e a URL passa ao endereço atual. */
const legacyPaths = new Map<string, RouteSection>([['/metas', 'goals'], ['/previsoes', 'planned'], ['/recorrencias', 'recurrences'], ['/dividas', 'debts']])

export const planningTabParams = { monthly: 'plano-mensal', projection: 'projecao', scenarios: 'cenarios' } as const
/** Aba antiga que virou horizonte da Projeção (FINUX-58): o link salvo continua valendo. */
const LEGACY_SIX_MONTHS = 'seis-meses'
export type PlanningTabKey = keyof typeof planningTabParams

/** Abas de Configurações (FINUX-60). "Dias úteis" era aba do Planejamento: o link salvo continua valendo. */
export const settingsTabParams = { calculation: 'calculo', days: 'dias-uteis', family: 'familia', integrations: 'integracoes', reset: 'apagar-dados' } as const
export type SettingsTabKey = keyof typeof settingsTabParams

/** Objetivos tem duas abas: os alvos de acumulação e o patrimônio (FINUX-66). */
export const goalsTabParams = { goals: 'objetivos', netWorth: 'patrimonio' } as const
export type GoalsTabKey = keyof typeof goalsTabParams

const COMPETENCE = /^\d{4}-(0[1-9]|1[0-2])$/
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
export const isCompetence = (value: string | null | undefined): value is string => value != null && COMPETENCE.test(value)
export const isAccountId = (value: string | null | undefined): value is string => value != null && GUID.test(value)

/** Escolha de conta na URL: ausente = padrão do módulo (conta principal); "todas" = consolidado; GUID = conta específica. */
export type AccountParam = { kind: 'default' } | { kind: 'all' } | { kind: 'account'; accountId: string }

export function accountToParam(choice: AccountParam): string | null {
  return choice.kind === 'all' ? 'todas' : choice.kind === 'account' ? choice.accountId.toLowerCase() : null
}

export interface AppRoute {
  section: RouteSection
  /** Somente parâmetros válidos (os inválidos são descartados e listados em `problems`). */
  params: URLSearchParams
  /** Nomes dos parâmetros ou do caminho que não eram válidos e foram ajustados para o padrão. */
  problems: string[]
  /** Aberta por um endereço antigo: a URL deve passar ao endereço atual, sem aviso (o link continua valendo). */
  legacy?: true
}

export function parseRoute(location: { pathname: string; search: string }): AppRoute {
  const path = location.pathname.length > 1 ? location.pathname.replace(/\/+$/, '') : location.pathname
  const raw = new URLSearchParams(location.search)
  const legacyTab = raw.get('aba') === LEGACY_SIX_MONTHS
  if (legacyTab) raw.set('aba', planningTabParams.projection)
  const commitmentTab = path === COMMITMENTS_PATH ? raw.get('aba') : null
  const commitment = (Object.entries(commitmentTabParams) as [CommitmentSection, string][]).find(([, param]) => param === commitmentTab)?.[0]
  const legacy = legacyPaths.get(path)
  const movedToSettings = path === sectionPaths.planning && raw.get('aba') === settingsTabParams.days
  const section = path === COMMITMENTS_PATH ? commitment ?? 'planned' : movedToSettings ? 'settings' : sectionByPath.get(path) ?? legacy
  const problems: string[] = section ? [] : ['endereço']
  if (commitmentTab !== null && !commitment) problems.push('aba') // sem "aba", Compromissos abre em Previsões
  const params = new URLSearchParams()
  const take = (name: string, valid: (value: string) => boolean) => {
    const value = raw.get(name)
    if (value === null) return
    if (valid(value)) params.set(name, name === 'conta' ? value.toLowerCase() : value)
    else problems.push(name)
  }
  const reportInvalidWhenPresent = (name: string, valid: (value: string) => boolean) => {
    const value = raw.get(name)
    if (value !== null && !valid(value)) problems.push(name)
  }
  if (section === 'settings') take('aba', value => Object.values(settingsTabParams).includes(value as never))
  else if (section === 'goals') take('aba', value => Object.values(goalsTabParams).includes(value as never))
  else if (section !== 'planning' && path !== COMMITMENTS_PATH) reportInvalidWhenPresent('aba', value => Object.values(planningTabParams).includes(value as never))
  // Cada destino aceita somente o seu contrato de URL. Assim, trocar de tela não
  // transporta filtros que tenham outro significado no novo módulo.
  if (section === 'planning') take('aba', value => Object.values(planningTabParams).includes(value as never))
  if (section === 'overview' || section === 'transactions' || section === 'calendar' || section === 'planning' || section === 'settings') take('competencia', isCompetence)
  if (section === 'overview' || section === 'transactions' || section === 'calendar' || section === 'planning') {
    take('conta', value => value === 'todas' || isAccountId(value))
  }
  if (section === 'calendar') take('tipo', value => value === 'Income' || value === 'Expense')
  if (section === 'transactions') take('tipo', value => value === 'Income' || value === 'Expense' || value === 'Transfer' || value === 'Payment')
  if (section === 'planning') take('recuperacao', value => value === '1')
  if (section !== 'planning') {
    reportInvalidWhenPresent('recuperacao', value => value === '1')
  }
  // Endereço desconhecido: os parâmetros não têm a quem se aplicar, então a Visão Geral abre com o padrão.
  if (!section) for (const name of [...params.keys()]) params.delete(name)
  return { section: section ?? 'overview', params, problems, ...(legacy || movedToSettings || (legacyTab && section === 'planning') ? { legacy: true } as const : {}) }
}

export function routeUrl(section: RouteSection, params?: URLSearchParams): string {
  const query = [isCommitmentSection(section) ? `aba=${commitmentTabParams[section]}` : '', params?.toString() ?? ''].filter(Boolean).join('&')
  return `${sectionPaths[section]}${query ? `?${query}` : ''}`
}

export function accountFromParams(params: URLSearchParams): AccountParam {
  const value = params.get('conta')
  return value === 'todas' ? { kind: 'all' } : isAccountId(value) ? { kind: 'account', accountId: value } : { kind: 'default' }
}

export function planningTabFromParams(params: URLSearchParams): PlanningTabKey | undefined {
  const value = params.get('aba')
  return (Object.entries(planningTabParams).find(([, param]) => param === value)?.[0]) as PlanningTabKey | undefined
}

export function settingsTabFromParams(params: URLSearchParams): SettingsTabKey {
  const value = params.get('aba')
  return (Object.entries(settingsTabParams).find(([, param]) => param === value)?.[0] as SettingsTabKey | undefined) ?? 'calculation'
}

export const goalsTabFromParams = (params: URLSearchParams): GoalsTabKey => params.get('aba') === goalsTabParams.netWorth ? 'netWorth' : 'goals'

export const problemNotice = 'Parte do link não era válida e foi ajustada para o padrão. Os dados abaixo correspondem aos filtros exibidos.'
export const unavailableAccountNotice = 'A conta do link não está disponível. Os dados abaixo correspondem ao padrão exibido.'

/** Destino em linguagem simples ("Entre para abrir a Agenda"). */
export const sectionPhrases: Record<RouteSection, string> = {
  overview: 'a Visão Geral', transactions: 'os Lançamentos', accounts: 'as Contas', cards: 'os Cartões', budgets: 'o Orçamento', calendar: 'a Agenda', goals: 'os Objetivos', planning: 'o Plano mensal',
  categories: 'as Categorias', recurrences: 'as Recorrências', planned: 'as Previsões', transfers: 'as Transferências', debts: 'as Dívidas', settings: 'as Configurações', automation: 'a Automação',
}

/**
 * Destino que o login deve devolver: só rota interna reconhecida e seus parâmetros válidos (o resto, como ?login=failed, cai fora).
 * Caminho desconhecido volta para a Visão Geral. O servidor ainda confere que a URL é local.
 */
export function loginReturnUrl(location: { pathname: string; search: string }, passthroughPaths: string[] = []): string {
  if (passthroughPaths.includes(location.pathname)) return location.pathname + location.search
  const route = parseRoute(location)
  return routeUrl(route.section, route.params)
}
