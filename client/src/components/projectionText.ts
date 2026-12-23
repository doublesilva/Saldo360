import type { PlanMonth, RiskLevel } from '../api/monthlyPlan'
import type { ProjectionMonth, ProjectionScenario, ProjectionScenarioName } from '../api/projection'
import { dataReasonText, explainReasons } from './dataQualityText'

/** Textos da projeção financeira (Entrega 3). Só apresentação: nenhum número é calculado aqui. */
export const scenarioLabels: Record<ProjectionScenarioName, string> = { Current: 'Já conhecido', Ceilings: 'Até as metas' }
export const scenarioHints: Record<ProjectionScenarioName, string> = {
  Current: 'Só o que o sistema já conhece: previsões, recorrências, parcelas, faturas, receita PJ e repasse.',
  Ceilings: 'Gastando em cada mês até as metas de cartões e de fora dos cartões. Com a taxa cadastrada na conta, inclui os juros do uso a mais do limite.',
}

/** Linha da tabela da projeção, igual para a conta PF e para as outras contas. */
export interface ProjectionRow { competence: string; result: string | null; closing: string | null; used: string | null; risk: RiskLevel | null }
export const rowOf = (month: ProjectionMonth, risk: RiskLevel | null): ProjectionRow =>
  ({ competence: month.competence, result: month.pf.result, closing: month.pf.closing, used: month.overdraft?.usedEnd ?? null, risk })
/** Conta sem a composição PJ e PF: a mesma linha, com a variação do saldo calculada pelo backend. */
export const planRowOf = (month: PlanMonth): ProjectionRow =>
  ({ competence: month.competence, result: month.balanceChange ?? null, closing: month.closingBalance, used: month.overdraftUsed ?? null, risk: month.risk })

/** Gravidade do aviso: `limit` não invalida a projeção (é um limite conhecido); `partial` a torna parcial e nunca garantida. */
export interface QualityMessage { text: string; severity: 'partial' | 'info' }
export const projectionQualityText: Record<string, QualityMessage> = {
  FoodCategoriesInferred: { severity: 'info', text: 'As categorias de alimentação foram inferidas pelo nome ("aliment…") e ainda não foram gravadas: selecione-as na configuração da provisão de alimentação.' },
  FoodProvisionCategoriesNotConfigured: { severity: 'partial', text: 'A provisão de alimentação não foi aplicada: nenhuma categoria alimentar está configurada.' },
  FoodProvisionDefaultAmount: { severity: 'info', text: 'A provisão de alimentação usa o valor de referência, ainda não gravado como configuração do orçamento.' },
  FoodKnownFromCategorizedPurchasesOnly: { severity: 'partial', text: 'A alimentação já reconhecida considera só compras de cartão com categoria alimentar: compras pendentes sem categoria não contam, e a estimativa pode ficar acima do necessário.' },
  ConsumptionProvisionInCards: { severity: 'info', text: 'A provisão de consumo dos cartões já está nas faturas previstas (valor configurado menos as compras novas já lançadas ou pendentes) e não é somada de novo.' },
  FoodProvisionEstimated: { severity: 'info', text: 'Inclui provisão de alimentação estimada no cartão (apenas a diferença ainda não reconhecida na fatura).' },
  OverdraftChargesNotEstimated: { severity: 'partial', text: 'Há uso projetado do cheque especial: juros e IOF futuros não são estimados e não estão no saldo. Não são zero, estão desconhecidos. Para estimá-los, informe a taxa do cheque especial em Configurações.' },
  OverdraftChargesEstimated: { severity: 'info', text: 'Os juros e o IOF do cheque especial são estimados pela taxa cadastrada na conta e já estão no saldo. No cenário até as metas entram também os do uso a mais do limite.' },
  CeilingTargetsNotDefined: { severity: 'partial', text: 'As metas de cartões e do total do orçamento não estão definidas: o cenário até as metas fica igual ao já conhecido neste mês.' },
  CardsCeilingExceeded: { severity: 'info', text: 'O consumo de cartões já excede a meta: o excesso é preservado, não reduzido.' },
  IncomeReceiptExceedsForecast: { severity: 'info', text: dataReasonText.IncomeReceiptExceedsForecast },
  OutsideCardsCeilingExceeded: { severity: 'info', text: 'As despesas fora dos cartões já excedem a meta: o excesso é preservado, não reduzido.' },
}

export function qualityMessage(code: string): QualityMessage {
  return projectionQualityText[code] ?? { severity: 'partial', text: explainReasons([code])[0] ?? dataReasonText.ProjectionUnavailable }
}

export interface QualityGroup { code: string; message: QualityMessage; competences: string[]; scenarios: ProjectionScenarioName[] }

/** Agrupa avisos repetidos por código, preservando as competências e os cenários em que ocorrem (ordem cronológica). */
export function groupQuality(scenarios: readonly ProjectionScenario[]): QualityGroup[] {
  const groups = new Map<string, { competences: Set<string>; scenarios: Set<ProjectionScenarioName> }>()
  for (const scenario of scenarios) for (const month of scenario.months) for (const code of month.quality) {
    const group = groups.get(code) ?? { competences: new Set<string>(), scenarios: new Set<ProjectionScenarioName>() }
    group.competences.add(month.competence); group.scenarios.add(scenario.name); groups.set(code, group)
  }
  return [...groups].map(([code, group]) => ({ code, message: qualityMessage(code), competences: [...group.competences].sort(), scenarios: [...group.scenarios] }))
    .sort((a, b) => Number(a.message.severity !== 'partial') - Number(b.message.severity !== 'partial') || a.code.localeCompare(b.code))
}

/** Notas gerais da projeção (não ligadas a uma competência), sem repetir códigos que já aparecem agrupados por competência. */
export function generalNotes(notes: readonly string[], groups: readonly QualityGroup[]): QualityGroup[] {
  const covered = new Set(groups.map(group => group.code))
  return notes.filter(code => !covered.has(code)).map(code => ({ code, message: qualityMessage(code), competences: [], scenarios: [] }))
}
