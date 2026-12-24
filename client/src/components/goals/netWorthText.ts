import type { AssetType, NetWorthGap, NetWorthKind, NetWorthLine } from '../../api/netWorth'
import { formatDate } from '../../money'

export const assetTypeLabels: Record<AssetType, string> = { RealEstate: 'Imóvel', Vehicle: 'Veículo', Investment: 'Investimento', Other: 'Outro bem' }

const kindLabels: Record<NetWorthKind, string> = { ...assetTypeLabels, Account: 'Conta', Overdraft: 'Cheque especial', Card: 'Cartão', Debt: 'Dívida', Tax: 'Imposto' }
const originText = {
  Entries: 'Calculado pelos lançamentos', Invoices: 'Calculado pelas faturas e parcelas', Informed: 'Informado por você', Reserve: 'Percentual sobre a receita recebida',
} as const

export const lineKind = (line: NetWorthLine) => `${kindLabels[line.kind]}${line.scope === 'PJ' ? ' PJ' : ''}`
export const lineSource = (line: NetWorthLine) => `${originText[line.origin]} · ${line.referenceDate ? formatDate(line.referenceDate) : 'sem data informada'}`

/** O que falta e o efeito no total: quem lê sabe se o número está maior ou menor do que deveria. */
export function gapText({ reason, name }: NetWorthGap): string {
  switch (reason) {
    case 'AccountWithoutBalance': return `${name}: sem saldo calculado. A conta ficou fora do total.`
    case 'AssetWithoutValuation': return `${name}: sem avaliação. O bem ficou fora do total.`
    case 'DebtWithoutBalance': return `${name}: dívida sem saldo devedor. O que você deve está menor do que o real.`
    case 'FinancingWithoutDebt': return 'Há financiamento pago todo mês sem dívida cadastrada. O que você deve está menor do que o real.'
    case 'AssetWithoutDebt': return `${name}: não há dívida deste tipo cadastrada. Se ainda há financiamento, cadastre a dívida; se não há, marque o bem como quitado.`
    case 'CardIncomplete': return `${name}: há parcelas ou faturas que não puderam ser lidas por completo. O valor devido pode ser maior.`
  }
}

export const needsDebt = (gap: NetWorthGap) => gap.reason === 'DebtWithoutBalance' || gap.reason === 'FinancingWithoutDebt' || gap.reason === 'AssetWithoutDebt'

/** Por que o indicador não tem valor, do que a pessoa resolve primeiro ao que depende do tempo. */
const blockers: [string, string][] = [
  ['NoIndependentCategories', 'Marque em Categorias quais receitas entram sem o seu trabalho.'],
  ['NoPersonalAccount', 'Cadastre uma conta pessoal ativa.'],
  ['NoEssentialCategories', 'Marque em Categorias quais despesas são essenciais.'],
  ['InsufficientHistory', 'São necessários três meses fechados com lançamentos nas contas pessoais.'],
  ['NoEssentialSpending', 'As categorias essenciais não tiveram gastos nos últimos três meses fechados.'],
  ['AccountWithoutBalance', 'Nenhuma conta pessoal tem saldo calculado. Informe o saldo inicial.'],
]
const caveats: Record<string, string> = {
  UncategorizedIncome: 'Há entradas sem categoria no período: a renda independente pode ser maior.',
  UncategorizedExpenses: 'Há despesas sem categoria no período: a média essencial pode ser maior, e este resultado, menor.',
  AccountWithoutBalance: 'Há conta pessoal sem saldo calculado: ela ficou fora da soma.',
}
export const independenceBlocker = (reasons: string[]) => blockers.find(([code]) => reasons.includes(code))?.[1] ?? 'Não foi possível ler as informações agora.'
export const independenceCaveats = (reasons: string[]) => reasons.flatMap(reason => caveats[reason] ?? [])
