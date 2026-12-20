// Rotas do shell autenticado, sem biblioteca: a seção vai no caminho e os filtros essenciais em parâmetros de consulta.
// Nada financeiro (nome, saldo, valor) vai na URL: só seção, competência (AAAA-MM), identificador de conta já aceito pela aplicação e tipo de evento.
// A API continua responsável por autorizar e resolver o escopo; aqui só se valida o formato e se descarta o que não for reconhecido.

export const sectionPaths = {
  overview: '/', transactions: '/lancamentos', accounts: '/contas', cards: '/cartoes', budgets: '/orcamento', calendar: '/agenda', goals: '/objetivos', planning: '/planejamento',
  categories: '/categorias', recurrences: '/recorrencias', planned: '/previsoes', transfers: '/transferencias', debts: '/dividas', settings: '/configuracoes', automation: '/automacao',
} as const

export type RouteSection = keyof typeof sectionPaths
const sectionByPath = new Map<string, RouteSection>([...(Object.entries(sectionPaths) as [RouteSection, string][]).map(([section, path]) => [path, section] as const),
  ['/metas', 'goals'] as const]) // endereço antigo de Objetivos, mantido para links salvos

export const planningTabParams = { monthly: 'plano-mensal', projection: 'projecao', six: 'seis-meses', calendar: 'dias-uteis', scenarios: 'cenarios' } as const
export type PlanningTabKey = keyof typeof planningTabParams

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
}

export function parseRoute(location: { pathname: string; search: string }): AppRoute {
  const path = location.pathname.length > 1 ? location.pathname.replace(/\/+$/, '') : location.pathname
  const section = sectionByPath.get(path)
  const problems: string[] = section ? [] : ['endereço']
  const raw = new URLSearchParams(location.search)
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
  if (section !== 'planning') reportInvalidWhenPresent('aba', value => Object.values(planningTabParams).includes(value as never))
  // Cada destino aceita somente o seu contrato de URL. Assim, trocar de tela não
  // transporta filtros que tenham outro significado no novo módulo.
  if (section === 'planning') take('aba', value => Object.values(planningTabParams).includes(value as never))
  if (section === 'overview' || section === 'transactions' || section === 'calendar' || section === 'planning') take('competencia', isCompetence)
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
  return { section: section ?? 'overview', params, problems }
}

export function routeUrl(section: RouteSection, params?: URLSearchParams): string {
  const query = params?.toString()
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
