import { formatBrlDecimal, formatDate } from '../../money'
import { addCalendarMonths, endOfMonth, formatMonthYear } from '../../dates'
import type { PlanActualScope } from '../../api/planActual'

// Textos e formatadores da Visão Geral. Valores monetários continuam sendo texto decimal exato: aqui só se formata, nunca se calcula.

export const money = (value: string | null | undefined) => value === null || value === undefined ? 'Indisponível' : formatBrlDecimal(value)
/** Valor monetário em texto maior que zero (só comparação de texto; nada é somado nem arredondado). */
export const isPositiveAmount = (value: string | null | undefined) => typeof value === 'string' && /^\d+\.\d{2}$/.test(value) && /[1-9]/.test(value)
/** Percentual em texto acima de 100 (alocado passou do alvo). */
export const exceedsHundred = (percent: string | null | undefined) => typeof percent === 'string' && /^\d+(\.\d+)?$/.test(percent)
  && (Number.parseInt(percent, 10) > 100 || (Number.parseInt(percent, 10) === 100 && /[1-9]/.test(percent.split('.')[1] ?? '')))
export const isNegative = (value: string | null | undefined) => typeof value === 'string' && /^-\d+\.\d{2}$/.test(value) && /[1-9]/.test(value)
export const percentText = (value: string | null) => value === null ? null : `${value.replace('.', ',')}%`

/** Largura de barra em CSS a partir do percentual em texto do servidor ("120.0" → "min(100%, 120.0%)"): sem converter para número. */
const PERCENT_TEXT = /^\d+(\.\d+)?$/
export const barWidth = (percent: string | null) => percent !== null && PERCENT_TEXT.test(percent) ? `min(100%, ${percent}%)` : '0%'
/** Valor inteiro (0–100) para leitores de tela; o percentual exibido continua sendo o texto do servidor. */
export const percentNow = (percent: string | null) => percent !== null && PERCENT_TEXT.test(percent) ? Math.min(100, Number.parseInt(percent, 10)) : 0

export const periodLabels = { Past: 'Mês encerrado', Current: 'Mês corrente', Future: 'Mês futuro' } as const

export const monthTitle = (competence: string) => formatMonthYear(`${competence}-01`)
export const shortMonth = (competence: string) => {
  const [year, month] = competence.split('-')
  const names = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez']
  return `${names[Number(month) - 1] ?? month}/${year.slice(2)}`
}

/** "DD/MM" de uma data civil. */
export const dayMonth = (date: string) => `${date.slice(8, 10)}/${date.slice(5, 7)}`
/** FINUX-10/21: período de um resultado, "01 a 31/12/2026"; com `through` no mês (mês corrente, realizado até hoje), "01 a 17/12/2026". */
export const periodRange = (competence: string, through?: string | null) => {
  const last = through && through.startsWith(competence) ? through : endOfMonth(`${competence}-01`)
  return `01 a ${formatDate(last)}`
}
/** Nome do mês da competência (ou a `offset` meses dela), em minúsculas. */
export const monthName = (competence: string, offset = 0) => formatMonthYear(addCalendarMonths(`${competence}-01`, offset)).split(' ')[0].toLowerCase()

/** "DD/MM/AAAA às HH:mm" no fuso do negócio: a data também é a de Brasília, não a do instante em UTC (21h às 23h59 não viram o dia seguinte). */
export const dateTime = (iso: string | null): string | null => {
  if (!iso) return null
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return null
  const p = brParts(date, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
  return `${p.day}/${p.month}/${p.year} às ${p.hour}:${p.minute}`
}

const brParts = (date: Date, options: Intl.DateTimeFormatOptions) => Object.fromEntries(new Intl.DateTimeFormat('pt-BR', { ...options, timeZone: 'America/Sao_Paulo' }).formatToParts(date).map(part => [part.type, part.value]))
/** "DD/MM às HH:mm" no fuso do negócio, ou null se o instante não for válido. */
export const dayTime = (iso: string): string | null => {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return null
  const p = brParts(date, { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
  return `${p.day}/${p.month} às ${p.hour}:${p.minute}`
}
/** "HH:mm" de um instante do navegador (horário em que a consulta respondeu). */
export const clockTime = (epoch: number): string => { const p = brParts(new Date(epoch), { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }); return `${p.hour}:${p.minute}` }
/** Valor monetário do servidor igual a zero ("0.00"): meta zero definida é diferente de meta ausente (nula). */
export const isZeroAmount = (value: string | null | undefined) => typeof value === 'string' && /^-?0+(\.0+)?$/.test(value)

export const unavailableBalanceReasons: Record<string, string> = {
  OpeningBalanceNotConfigured: 'Sem saldo inicial configurado', BeforeOpeningBalanceDate: 'Anterior ao saldo inicial', Unavailable: 'Não foi possível calcular',
}

/** Explicações curtas das ressalvas do servidor (códigos de `reasons`). Ficam em detalhe expansível, não no corpo da tela. */
export const reasonText: Record<string, string> = {
  MovementsInReview: 'Há movimentações do banco aguardando sua decisão: elas ainda não entram nos totais.',
  MovementsIgnoredByUser: 'Há movimentações do banco que você ignorou: elas não entram nos totais.',
  PartialPeriod: 'O histórico importado não cobre o mês inteiro.',
  CardCoverageIncomplete: 'Parte das obrigações dos cartões ainda é estimativa ou aguarda a fatura do banco.',
  DebtCoverageIncomplete: 'Há parcelas de dívida sem conta responsável.',
  PendingBankAmbiguous: 'Há débito bancário pendente que pode já estar na agenda: não foi somado ao saldo projetado.',
  IncomeForecastInferred: 'Receita PJ inferida do faturamento recente: estimativa, não garantida.',
  TaxReserveNotConfigured: 'Reserva de tributos não configurada: a disponibilidade da PJ não desconta tributos.',
  TransferDependsOnInferredIncome: 'O repasse PJ → PF projetado depende de receita inferida.',
  IncomeReceiptOverdue: 'Há valor a receber com data vencida: segue identificado, mas não entra no caixa de hoje.',
  IncomeReceiptUnidentified: 'Há entrada bancária sem pagador reconhecido no mês do recebimento: não liquida a previsão e pode duplicá-la.',
  IncomeReceiptExceedsForecast: 'Recebimento acima do esperado: o valor efetivo foi preservado.',
  IncomeReceiptAmbiguous: 'Mais de uma competência disputa o mesmo recebimento: a associação é ambígua e a projeção é parcial.',
  PlanNotAttributable: 'O orçamento por categoria vale para todas as contas; escolha “Todas as contas” para compará-lo.',
  PlanNotDefined: 'Não há valor planejado para este mês.',
  PlannedBaseIncomplete: 'O planejado cobre só parte do que foi medido; por isso não há percentual.',
  MissingPayerAccount: 'Há cartões sem conta pagadora.',
  InsufficientHistory: 'Histórico insuficiente para comparar com o início do mês.',
  NoBankObservation: 'Sem observação de saldo do banco.',
  ProjectionUnavailable: 'Sem saldo projetado confiável.',
  BankBalanceDivergence: 'Há diferença entre o saldo bancário observado e o saldo calculado.',
  FuturePeriod: 'Mês futuro: só há projeção.',
  'Cards:WeakSchedule': 'Cartões: o ciclo da fatura ainda não foi confirmado pelo histórico do banco.',
  'Cards:AwaitingBankBill': 'Cartões: aguardando a fatura do banco.',
  'Cards:UnprojectedInstallments': 'Cartões: há parcelas sem mês definido.',
  'Cards:AmbiguousInstallments': 'Cartões: há parcelamentos ambíguos.',
  'Cards:SyncAttention': 'Cartões: a conexão com o banco pede atenção.',
  'Cards:NoBankHistory': 'Cartões: sem faturas do banco.',
  'Cards:KnownWithoutDueDate': 'Cartões: obrigação conhecida sem vencimento.',
}
export const explain = (reasons: string[]) => reasons.map(reason => reasonText[reason]).filter((text): text is string => Boolean(text))

export const scopeLabel = (scope: Pick<PlanActualScope, 'kind' | 'accountName'>) =>
  scope.kind === 'all' || !scope.accountName ? 'Todas as contas' : scope.kind === 'primary' ? `Conta principal · ${scope.accountName}` : scope.accountName

/** Rótulos dos componentes do fluxo de caixa (códigos do servidor). */
export const componentText: Record<string, string> = {
  IncomeRealized: 'Receitas recebidas', IncomePending: 'Receitas previstas a receber', TransfersReceived: 'Transferências recebidas',
  PendingTransfersReceived: 'Transferências previstas a receber', PendingTransfersSent: 'Transferências previstas a enviar',
  BankExpenses: 'Despesas pagas pela conta', CardInvoicePayments: 'Faturas de cartão pagas', PendingPlanned: 'Despesas e parcelas de dívidas e financiamentos pendentes',
  PendingBank: 'Despesas bancárias pendentes', PendingCardInvoices: 'Faturas de cartão ainda devidas', TransfersSent: 'Transferências enviadas',
}
export const resultStatusText = { Positive: 'Positivo', Negative: 'Negativo', Neutral: 'Neutro', Unavailable: 'Indisponível' } as const
export const bridgeReasonText: Record<string, string> = {
  BankDifferenceExplainedByPending: 'A diferença na data de referência é um débito que o banco já descontou do saldo, mas ainda mostra como pendente.',
  BankBalanceDivergence: 'A diferença na data de referência permanece aberta na conciliação bancária.',
  CutoffMismatch: 'As contas têm posições bancárias de datas diferentes.',
  BridgeMovementsUnavailable: 'Os movimentos desde a referência bancária estão indisponíveis.',
  BridgeNotReconciled: 'Os dados existentes não explicam toda a diferença: a projeção é parcial.', NoBankBalance: 'Sem saldo observado do banco: a ponte não pode ser montada.',
  ProjectionUnavailable: 'Sem saldo projetado confiável.', ClosedMonth: 'Mês encerrado: vale o saldo realizado.',
}
export const resultReasonText: Record<string, string> = {
  PlanPartial: 'Há ressalvas nos dados do mês: o resultado é parcial.', TransfersUnavailable: 'As transferências da conta não puderam ser lidas: o resultado de caixa é parcial.',
}

/** Motivo pelo qual a meta de recuperação ainda não pôde ser fixada (códigos do servidor). */
export const recoveryPendingText: Record<string, string> = {
  // CardCoverageIncomplete aqui vem da projeção dos cartões (fatura ainda estimada ou não fechada pelo banco), não de fatura sem conta pagadora.
  ProjectionUnavailable: 'não há projeção confiável do fechamento', CardCoverageIncomplete: 'parte das faturas dos cartões ainda é estimativa ou aguarda o fechamento pelo banco',
  DebtCoverageIncomplete: 'há parcelas de dívida sem conta responsável', NoBankObservation: 'o banco ainda não informou o saldo',
}

/** T-escopo: conta efetiva resolvida pela API (nunca o nome da opção "Conta principal"). */
export const effectiveScopeLabel = (scope: { kind: 'primary' | 'all' | 'account'; accountName: string | null; primaryMissing?: boolean }) =>
  scope.accountName && scope.kind !== 'all' ? scope.accountName : scope.kind === 'primary' && scope.primaryMissing ? 'Todas as contas (sem conta principal definida)' : 'Todas as contas'
