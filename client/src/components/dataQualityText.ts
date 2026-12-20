import { shortMonth } from './overview/overviewText'

/**
 * Motivos de dado parcial ou indisponível (FINUX-07), com um só texto por código do servidor para todas as telas. Cada frase diz a causa e, depois dos dois-pontos,
 * o efeito no valor mostrado. `layout-tests/DataQualityText.test.ts` confere que todo motivo de cobertura declarado no servidor tem texto aqui.
 */
export const dataReasonText: Record<string, string> = {
  // Lançamentos e histórico
  MovementsInReview: 'Há movimentações do banco aguardando sua decisão: o valor delas ainda não está somado.',
  MovementsIgnoredByUser: 'Há movimentações do banco que você ignorou: o valor delas não está somado.',
  PartialPeriod: 'O histórico importado não cobre o mês inteiro: o que aconteceu antes dele não está somado.',
  // Cartões
  CardCoverageIncomplete: 'Parte das faturas dos cartões ainda é estimativa ou aguarda o banco: o valor pode mudar quando elas fecharem.',
  CardObligationUnallocated: 'Há fatura de cartão sem conta pagadora ou sem vencimento: ela não está descontada do saldo projetado.',
  MissingPayerAccount: 'Há cartão sem conta pagadora: a fatura dele não entra no orçamento PF nem no saldo projetado.',
  WeakSchedule: 'A data de fechamento de um cartão ainda não foi confirmada pelo histórico do banco: compras podem mudar de fatura.',
  AwaitingBankBill: 'Uma fatura já fechou e o banco ainda não informou o total: o valor usa só as compras conhecidas.',
  UnprojectedInstallments: 'Há parcelas restantes sem mês confirmado: elas não estão somadas nas próximas faturas.',
  AmbiguousInstallments: 'Há compras parceladas iguais ou com valores diferentes entre si: as parcelas futuras delas não estão somadas.',
  SyncAttention: 'A conexão de um cartão com o banco pede atenção: compras recentes podem faltar.',
  NoBankHistory: 'Um cartão ainda não tem fatura informada pelo banco: o valor usa só as compras conhecidas.',
  KnownWithoutDueDate: 'Há obrigação de cartão sem vencimento: ela não está somada em nenhum mês.',
  NoCardsRegistered: 'Nenhum cartão cadastrado: faturas e compras de cartão não estão na projeção.',
  // Dívidas e débitos do banco
  DebtCoverageIncomplete: 'Há parcelas de dívida sem conta responsável: elas entram no total de todas as contas, mas não no saldo de nenhuma delas.',
  PendingBankAmbiguous: 'Há débito pendente no banco que pode já estar na Agenda: ele não foi somado e as saídas podem ser maiores.',
  // Receita PJ e repasse
  IncomeForecastNotConfigured: 'Receita PJ sem previsão aprovada: nenhuma receita futura entra na projeção.',
  IncomeForecastDismissed: 'A previsão deste recebimento foi descartada: ela não está somada.',
  IncomeForecastInferred: 'Receita PJ inferida do faturamento recente (mediana de seis meses): é estimativa e o valor recebido pode ser outro.',
  TaxReserveNotConfigured: 'Reserva de tributos não configurada: a disponibilidade da PJ não desconta tributos.',
  TransferDependsOnInferredIncome: 'O repasse PJ → PF projetado depende de receita estimada: ele pode ser menor.',
  IncomeReceiptOverdue: 'Há valor a receber com data vencida: segue identificado, mas não entra no caixa de hoje.',
  IncomeReceiptUnidentified: 'Há entrada bancária sem pagador reconhecido no mês do recebimento: não liquida a previsão e pode duplicá-la.',
  IncomeReceiptExceedsForecast: 'O recebimento veio acima do esperado: vale o valor recebido.',
  IncomeReceiptAmbiguous: 'Mais de uma competência disputa o mesmo recebimento: a receita do mês pode mudar quando a disputa for resolvida.',
  // Planejado
  PlanNotAttributable: 'O orçamento por categoria vale para todas as contas; escolha “Todas as contas” para compará-lo.',
  PlanNotDefined: 'Não há valor planejado para este mês: falta com o que comparar.',
  PlannedBaseIncomplete: 'O planejado cobre só parte do que foi medido; por isso não há percentual.',
  // Saldo e conciliação
  InsufficientHistory: 'Histórico insuficiente para comparar com o início do mês: a variação fica sem valor.',
  NoBankObservation: 'O banco ainda não informou o saldo: não há com o que conferir o valor calculado.',
  OverdraftNotDerivableFromBalance: 'O uso do cheque especial informado pelo banco não bate com o saldo da conta: a variação no mês fica sem valor.',
  RealizedBalanceUnavailable: 'Há conta sem saldo inicial: ela não está somada no saldo de hoje.',
  ProjectionUnavailable: 'Faltam dados para projetar o saldo: o fechamento fica sem valor.',
  PartialMonthFrom: 'O saldo só existe a partir do saldo inicial da conta: o começo do mês fica fora do cálculo.',
  OpeningBalanceNotConfigured: 'Há conta sem saldo inicial configurado: o saldo não pode ser calculado.',
  BeforeOpeningBalanceDate: 'O período começa antes do saldo inicial da conta: o saldo não pode ser calculado.',
  BankBalanceDivergence: 'O saldo do banco e o calculado são diferentes: a diferença permanece aberta na conciliação bancária.',
  BankDifferenceExplainedByPending: 'O banco já descontou do saldo um débito que ainda mostra como pendente: é essa a diferença para o saldo calculado.',
  FuturePeriod: 'Mês futuro: só há projeção.',
  ClosedMonth: 'Mês encerrado: vale o saldo realizado.',
  CutoffMismatch: 'As contas têm posições bancárias de datas diferentes: entradas e saídas até o fechamento ficam sem valor.',
  BridgeMovementsUnavailable: 'Os movimentos desde a referência bancária não puderam ser lidos: entradas e saídas até o fechamento ficam sem valor.',
  BridgeNotReconciled: 'Os dados existentes não explicam toda a diferença: o que falta aparece como diferença não explicada.',
  NoBankBalance: 'O banco ainda não informou o saldo: não há ponto de partida para chegar ao fechamento.',
  // Resultado do mês e blocos da Visão Geral
  PlanPartial: 'Há ressalvas nas receitas ou nas despesas do mês: o resultado pode mudar.',
  TransfersUnavailable: 'As transferências da conta não puderam ser lidas: elas não estão no resultado de caixa.',
  ReconciliationCoverage: 'O saldo do banco e o saldo calculado pelos lançamentos ainda não foram conciliados: um dos dois pode estar incompleto.',
  BankDataUnavailable: 'O banco ainda não informou os dados necessários: não há comparação com o saldo calculado.',
  AccountsNotComparable: 'Há movimentações aguardando decisão ou histórico incompleto: parte das contas fica fora da comparação com o banco.',
  NoBankPosition: 'Há conta sem saldo informado pelo banco: ela fica fora da comparação.',
  NoAccountsInScope: 'Não há contas neste recorte: o fluxo de caixa fica sem valor.',
  OpeningBalanceUnavailable: 'Falta saldo inicial em pelo menos uma conta: ela não está somada.',
  CashFlowIdentityMismatch: 'O saldo inicial e os movimentos não explicam o fechamento calculado: algum lançamento pode faltar.',
  TransferSnapshotMismatch: 'As transferências mudaram durante a leitura: atualize para ver os valores atuais.',
  AccountBalanceCoverage: 'O saldo de pelo menos uma conta não pôde ser lido: ela fica sem valor.',
}
/** Leitura de um bloco que falhou: o servidor manda só o nome da cobertura do bloco. */
const failedBlock = 'A leitura deste bloco falhou: os valores dele não aparecem. Atualize a página para tentar de novo.'
for (const code of ['AgendaCoverage', 'CardPaymentCoverage', 'GoalCoverage', 'BudgetCoverage', 'TransactionCoverage', 'ClassificationCoverage', 'TransferCoverage', 'CashFlowCoverage', 'MonthlyResultCoverage', 'BalanceBridgeCoverage'])
  dataReasonText[code] = failedBlock

/** Falta de planejado é falta de comparação, não de dado: nunca explica um valor medido. */
const planReasons = new Set(['PlanNotDefined', 'PlanNotAttributable', 'PlannedBaseIncomplete'])
export const withoutPlanReasons = (codes: string[]) => codes.filter(code => !planReasons.has(code))

/** "Cards:WeakSchedule" e "ProjectionUnavailable:BeforeOpeningBalanceDate" trazem o motivo específico depois dos dois-pontos. */
const specific = (code: string): string => {
  const [prefix, detail] = code.split(':')
  return detail && dataReasonText[detail] ? detail : prefix
}
const cardReasons = new Set(['WeakSchedule', 'AwaitingBankBill', 'UnprojectedInstallments', 'AmbiguousInstallments', 'SyncAttention', 'NoBankHistory', 'KnownWithoutDueDate'])

/** Textos dos motivos, na ordem recebida e sem repetir. O aviso genérico sai quando a mesma lista já traz o motivo específico. */
export function explainReasons(codes: readonly string[]): string[] {
  const known = [...new Set(codes.map(specific))].filter(code => dataReasonText[code])
  const generic = new Set([...(known.some(code => cardReasons.has(code)) ? ['CardCoverageIncomplete'] : []), ...(known.length > 1 ? ['PlanPartial'] : [])])
  return [...new Set(known.filter(code => !generic.has(code)).map(code => dataReasonText[code]))]
}

/** Motivos de uma tabela de meses: cada um com os meses que afeta; sem os meses quando vale para todos. */
export function explainByMonth(months: readonly { competence: string; reasons: readonly string[] }[]): string[] {
  const affected = new Map<string, string[]>()
  for (const month of months) for (const text of explainReasons(month.reasons)) affected.set(text, [...(affected.get(text) ?? []), month.competence])
  return [...affected].map(([text, competences]) => competences.length === months.length ? text : `${competences.map(shortMonth).join(', ')} · ${text}`)
}
