import { describe, expect, it } from 'vitest'
import { accountFromParams, accountToParam, goalsTabFromParams, loginReturnUrl, parseRoute, planningTabFromParams, settingsTabFromParams, routeUrl } from './routing'

const ACCOUNT = '3f2b8c1e-5a47-4d0e-9b61-0c7d2a9e4f10'
const at = (pathname: string, search = '') => parseRoute({ pathname, search })

describe('rotas do shell autenticado', () => {
  it('a seção vem do caminho e a raiz é a Visão Geral', () => {
    expect(at('/').section).toBe('overview')
    expect(at('/agenda').section).toBe('calendar')
    expect([at('/objetivos').section, at('/metas').section, at('/metas').problems]).toEqual(['goals', 'goals', []]) // endereço antigo de Objetivos continua valendo
    expect(at('/planejamento/').section).toBe('planning')
    expect(at('/agenda').problems).toEqual([])
  })

  it('Compromissos: a aba escolhe a tela e os endereços antigos continuam valendo (FINUX-57)', () => {
    expect([at('/compromissos', '?aba=previsoes').section, at('/compromissos', '?aba=recorrencias').section, at('/compromissos', '?aba=dividas').section]).toEqual(['planned', 'recurrences', 'debts'])
    expect([at('/compromissos').section, at('/compromissos').problems]).toEqual(['planned', []]) // sem aba, abre em Previsões
    expect([at('/compromissos', '?aba=x').section, at('/compromissos', '?aba=x').problems]).toEqual(['planned', ['aba']])
    expect(at('/compromissos', '?aba=dividas').legacy).toBeUndefined()
    for (const [path, section] of [['/previsoes', 'planned'], ['/recorrencias', 'recurrences'], ['/dividas', 'debts'], ['/metas', 'goals']] as const) {
      const route = at(path)
      expect([route.section, route.problems, route.legacy]).toEqual([section, [], true])
    }
    expect([routeUrl('planned'), routeUrl('recurrences'), routeUrl('debts')]).toEqual(['/compromissos?aba=previsoes', '/compromissos?aba=recorrencias', '/compromissos?aba=dividas'])
    expect(loginReturnUrl({ pathname: '/dividas', search: '' })).toBe('/compromissos?aba=dividas')
  })

  it('caminho desconhecido cai na Visão Geral e é reportado', () => {
    const route = at('/nao-existe')
    expect(route.section).toBe('overview')
    expect(route.problems).toEqual(['endereço'])
  })

  it('mantém só parâmetros válidos e reporta os demais', () => {
    const route = at('/agenda', '?competencia=2026-13&conta=nome-da-conta&tipo=Transfer&aba=x&recuperacao=2&extra=1')
    expect([...route.params.keys()]).toEqual([])
    expect(route.problems).toEqual(['aba', 'competencia', 'conta', 'tipo', 'recuperacao'])
    const valid = at('/agenda', `?competencia=2026-11&conta=${ACCOUNT.toUpperCase()}&tipo=Expense`)
    expect(valid.problems).toEqual([])
    expect(valid.params.get('conta')).toBe(ACCOUNT)
    expect(routeUrl('calendar', valid.params)).toBe(`/agenda?competencia=2026-11&conta=${ACCOUNT}&tipo=Expense`)
  })

  it('conta: ausente é o padrão, "todas" é o consolidado e só GUID vira conta específica', () => {
    expect(accountFromParams(at('/agenda').params)).toEqual({ kind: 'default' })
    expect(accountFromParams(at('/agenda', '?conta=todas').params)).toEqual({ kind: 'all' })
    expect(accountFromParams(at('/agenda', `?conta=${ACCOUNT}`).params)).toEqual({ kind: 'account', accountId: ACCOUNT })
    expect(accountToParam({ kind: 'default' })).toBeNull()
    expect(accountToParam({ kind: 'all' })).toBe('todas')
  })

  it('aba do planejamento usa nomes legíveis', () => {
    expect(planningTabFromParams(at('/planejamento', '?aba=projecao').params)).toBe('projection')
    // Seis meses virou horizonte da Projeção (FINUX-58): o link salvo abre a tela de hoje, com o mesmo recorte e sem aviso.
    const old = at('/planejamento', `?aba=seis-meses&competencia=2026-11&conta=${ACCOUNT}&recuperacao=1`)
    expect([old.legacy, old.problems]).toEqual([true, []])
    expect(routeUrl(old.section, old.params)).toBe(`/planejamento?aba=projecao&competencia=2026-11&conta=${ACCOUNT}&recuperacao=1`)
    expect(planningTabFromParams(at('/planejamento').params)).toBeUndefined()
  })

  it('Configurações tem abas; "dias úteis" saiu do Planejamento e o link salvo leva à aba nova, no mesmo mês (FINUX-60)', () => {
    const old = at('/planejamento', '?aba=dias-uteis&competencia=2026-11')
    expect([old.section, old.legacy, old.problems]).toEqual(['settings', true, []])
    expect(routeUrl(old.section, old.params)).toBe('/configuracoes?aba=dias-uteis&competencia=2026-11')
    expect(settingsTabFromParams(old.params)).toBe('days')
    expect(settingsTabFromParams(at('/configuracoes').params)).toBe('calculation')
    expect(settingsTabFromParams(at('/configuracoes', '?aba=integracoes').params)).toBe('integrations')
    expect(at('/configuracoes', '?aba=projecao').problems).toEqual(['aba'])
  })

  it('Objetivos tem a aba Patrimônio; sem "aba" abre os objetivos e uma aba de outra tela é recusada (FINUX-66)', () => {
    const tab = at('/objetivos', '?aba=patrimonio')
    expect([tab.section, tab.problems, goalsTabFromParams(tab.params)]).toEqual(['goals', [], 'netWorth'])
    expect(routeUrl(tab.section, tab.params)).toBe('/objetivos?aba=patrimonio')
    expect(goalsTabFromParams(at('/objetivos').params)).toBe('goals')
    expect(at('/objetivos', '?aba=projecao').problems).toEqual(['aba'])
    expect(at('/configuracoes', '?aba=patrimonio').problems).toEqual(['aba'])
  })

  it('a URL nunca carrega nome, saldo ou valor: só os parâmetros conhecidos', () => {
    const route = at('/agenda', '?competencia=2026-11&saldo=1234&nome=Itau')
    expect([...route.params.keys()]).toEqual(['competencia'])
  })

  it('o retorno do login preserva só rota interna reconhecida e parâmetros válidos', () => {
    expect(loginReturnUrl({ pathname: '/agenda', search: '?competencia=2026-09&tipo=Expense&login=failed&ref=x' })).toBe('/agenda?competencia=2026-09&tipo=Expense')
    expect(loginReturnUrl({ pathname: '/planejamento', search: `?aba=seis-meses&competencia=2026-11&conta=${ACCOUNT}&recuperacao=1` })).toBe(`/planejamento?aba=projecao&competencia=2026-11&conta=${ACCOUNT}&recuperacao=1`)
    expect(loginReturnUrl({ pathname: '/agenda', search: '?competencia=2026-13' })).toBe('/agenda')
    expect(loginReturnUrl({ pathname: '/lancamentos', search: `?competencia=2026-11&conta=${ACCOUNT}&tipo=Payment&login=failed` })).toBe(`/lancamentos?competencia=2026-11&conta=${ACCOUNT}&tipo=Payment`)
    expect(loginReturnUrl({ pathname: '/contas', search: '?competencia=2026-11&tipo=Expense' })).toBe('/contas')
  })

  it('Lançamentos aceita seu recorte e Contas descarta parâmetros de outros destinos', () => {
    const entries = at('/lancamentos', `?competencia=2026-11&conta=${ACCOUNT}&tipo=Transfer&aba=seis-meses`)
    expect(routeUrl(entries.section, entries.params)).toBe(`/lancamentos?competencia=2026-11&conta=${ACCOUNT}&tipo=Transfer`)
    expect(entries.problems).toEqual([])
    const accounts = at('/contas', `?competencia=2026-11&conta=${ACCOUNT}&tipo=Expense`)
    expect(routeUrl(accounts.section, accounts.params)).toBe('/contas')
  })

  it('destino inválido ou externo volta para a Visão Geral', () => {
    expect(loginReturnUrl({ pathname: '/nao-existe', search: '?competencia=2026-09' })).toBe('/')
    expect(loginReturnUrl({ pathname: '//evil.invalid/agenda', search: '' })).toBe('/')
    expect(loginReturnUrl({ pathname: '/https://evil.invalid', search: '' })).toBe('/')
  })

  it('caminhos liberados (convite) mantêm o endereço original', () => {
    expect(loginReturnUrl({ pathname: '/convite', search: '?x=1' }, ['/convite'])).toBe('/convite?x=1')
  })
})
