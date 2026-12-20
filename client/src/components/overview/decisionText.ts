import type { DecisionOverdraftCost, DecisionVerdict } from '../../api/overview'
import { formatDate } from '../../money'
import { explainReasons } from '../dataQualityText'
import { coverageLabels } from '../monthlyPlanText'
import { isPositiveAmount, money, unavailableBalanceReasons } from './overviewText'

// T11.1: textos da decisão financeira usados pelos pontos de atenção. Nenhum valor é calculado aqui: o servidor entrega estados, datas e valores; este módulo só os descreve.

/**
 * FINUX-34: textos fixos do veredito do servidor. `label` é o rótulo curto (Saúde financeira), `title` a resposta e `impact` a explicação com data e valor. Nada é decidido aqui:
 * estado, causa, datas e valores vêm prontos; o estado também é texto, então nunca depende só de cor.
 */
export interface VerdictText { label: string; title: string; impact: string; /** Só o caminho sem receitas estimadas (vazio quando não piora): o resto já tem campo próprio na Saúde financeira. */ withoutInferred: string }

export function verdictText(v: DecisionVerdict, consolidated: boolean): VerdictText {
  const minimum = v.minimumBalance !== null && v.minimumDate ? `Menor saldo previsto de ${money(v.minimumBalance)} em ${formatDate(v.minimumDate)}.` : ''
  const account = consolidated && v.accountName ? ` Conta mais apertada: ${v.accountName}.` : ''
  const withoutFrom = v.withoutInferredCriticalDate ? ` a partir de ${formatDate(v.withoutInferredCriticalDate)}` : ''
  const withoutLacking = v.withoutInferredDeficit ? ` (faltariam ${money(v.withoutInferredDeficit)})` : ''
  const without = v.withoutInferredState === 'Insufficient'
    ? v.withoutInferredHasOverdraftLimit ? `Sem a receita estimada, o limite do cheque especial não cobre${withoutFrom}${withoutLacking}.`
      : `Sem a receita estimada, a conta ficaria negativa${withoutFrom}${withoutLacking} e não tem cheque especial.`
    : v.withoutInferredState === 'CoveredWithCredit'
      ? `Sem a receita estimada, o saldo ficaria negativo${v.withoutInferredCriticalDate ? ` a partir de ${formatDate(v.withoutInferredCriticalDate)}` : ''} e dependeria do cheque especial.` : ''
  const withoutAccount = consolidated && v.withoutInferredAccountName ? ` Conta: ${v.withoutInferredAccountName}.` : ''
  const exit = v.overdraftExitDate ? ` Saída do cheque especial prevista em ${formatDate(v.overdraftExitDate)}.` : ''
  const join = (...parts: string[]) => parts.filter(Boolean).join(' ').replace(/\s+/g, ' ').trim()
  const inferred = v.cause === 'DependsOnInferredIncome'
  const answer = ((): Omit<VerdictText, 'withoutInferred'> => {
  switch (v.state) {
    case 'Covered': return inferred
      ? { label: 'Cobertos com receita estimada', title: 'Os compromissos estão cobertos, mas dependem da receita estimada.', impact: join(without, withoutAccount) }
      : { label: coverageLabels.Covered, title: 'Seus compromissos estão cobertos.', impact: join(minimum, account) }
    case 'CoveredWithCredit': return inferred
      ? { label: 'Depende de crédito e de receita estimada', title: 'Os pagamentos dependem do cheque especial e da receita estimada.', impact: join(without, withoutAccount, minimum, account) }
      : { label: coverageLabels.CoveredWithCredit, title: 'Os pagamentos dependem do cheque especial.', impact: join('É crédito do banco, não saldo seu.', minimum, account, exit) }
    case 'Insufficient': return {
      label: coverageLabels.Insufficient, title: v.criticalDate ? `Há risco de insuficiência em ${formatDate(v.criticalDate)}.` : 'Há risco de insuficiência.',
      impact: join(v.deficit === null ? 'O valor do déficit ainda não pode ser calculado.'
        : v.hasOverdraftLimit ? `Déficit estimado de ${money(v.deficit)}: o saldo passa do limite do cheque especial.`
          : `Déficit estimado de ${money(v.deficit)}: o saldo fica negativo e a conta não tem cheque especial.`, account),
    }
    default: return { label: coverageLabels.Unavailable, title: 'Não é possível confirmar a cobertura com os dados disponíveis.', impact: unavailableReason(v.cause) ?? '' }
  }
  })()
  return { ...answer, withoutInferred: join(without, withoutAccount) }
}

/**
 * FINUX-37: de que é feito o custo do cheque especial no mês. Com uma origem só, basta dizer qual; com mais de uma, cada parcela leva o valor. Os valores vêm somados do servidor.
 * `null` sem valor: falta a taxa da conta.
 */
export function overdraftCostDetail(cost: DecisionOverdraftCost): string | null {
  if (cost.total === null) return null
  const parts = ([[cost.debited, 'já debitados'], [cost.registered, 'por debitar'], [cost.estimated, 'estimados']] as const).filter(([value]) => isPositiveAmount(value))
  const origin = parts.length === 1 ? parts[0][1] : parts.map(([value, label]) => `${money(value)} ${label}`).join(' + ')
  const next = cost.nextDebitDate ? ` · próximo débito em ${formatDate(cost.nextDebitDate)}` : ''
  return `${origin}${next}${cost.accountsWithoutRate.length > 0 ? ` · ${withoutRate(cost)}` : ''}`
}
const withoutRate = (cost: DecisionOverdraftCost) => `sem ${cost.accountsWithoutRate.join(', ')}: falta a taxa`
export const missingRateText = (cost: DecisionOverdraftCost) => `Para estimar, cadastre em Contas a taxa e o dia do débito dos juros (${cost.accountsWithoutRate.join(', ')}).`

/** A frase do custo para a explicação do veredito; vazia quando não há valor. */
export const overdraftCostSentence = (cost: DecisionOverdraftCost | null | undefined) =>
  cost && isPositiveAmount(cost.total) ? ` Juros e IOF do cheque especial no mês: ${money(cost.total)} (${overdraftCostDetail(cost)}).` : ''

const caveatText: Record<string, string> = {
  CardCoverageIncomplete: 'Há faturas de cartão sem conta pagadora: elas não estão descontadas do saldo projetado.',
  DebtCoverageIncomplete: 'Há parcelas de dívida sem conta responsável: elas não contam no saldo de nenhuma conta.',
  PendingBankAmbiguous: 'Há débitos pendentes do banco que não puderam ser associados com segurança a uma obrigação: eles não foram somados e as saídas podem ser maiores.',
  BalanceDivergentFromBank: 'O saldo calculado diverge do saldo informado pelo banco.',
  OverdraftLimitNotInformed: 'O limite do cheque especial não está cadastrado: nenhum crédito foi considerado.',
  DependsOnInferredIncome: 'O resultado depende de receitas estimadas, que não são entradas garantidas.',
  BalanceNotVerifiedWithBank: 'O saldo calculado não pôde ser conferido com o banco.',
  PositionsInconsistent: 'Os dados mudaram durante a leitura. Atualize para ver um retrato consistente.',
}
export const caveat = (code: string) => caveatText[code] ?? explainReasons([code])[0] ?? 'Parte dos dados ainda não pôde ser conferida: o resultado pode mudar.'

export const unavailableReason = (reason: string | null) => reason === null ? null
  : reason === 'ClosedCompetence' ? 'Competência encerrada: a cobertura só é analisada do mês corrente em diante.'
    : reason === 'NoAccounts' ? 'Não há contas bancárias no recorte.'
      : reason === 'BalanceUnavailable' ? 'O saldo projetado não pôde ser calculado.' : unavailableBalanceReasons[reason] ?? reason
