import type { IntegratedMonth } from '../api/monthlyPlan'
import { formatDate } from '../money'
import { formatMonthYear } from '../dates'
import { incomeSourceLabels, money, overdraftStateLabels, plannedMoney } from './monthlyPlanText'

// Composição das contas PJ e PF em um mês (PROJ-01): receita estimada, disponibilidade para repasse, transferências, meta de cartões e recuperação do limite. Tudo vem do backend.
// Repasse não é receita nem despesa; estimativa não aprovada não entra; fonte ausente é dita como ausente.
/** `shown`: as outras seções do detalhe da conta PF já trazem este valor. */
type Row = { group: string; label: string; cell: (month: IntegratedMonth) => string; shown?: true }

const percent = (value: string | null) => value === null ? 'Sem meta' : `${value.replace('.', ',')}%`

/** Sem cartões vinculados o consumo é desconhecido: nunca é mostrado como R$ 0,00 nem como cobertura completa. */
const cardFigure = (month: IntegratedMonth, value: string) => month.cards.applicable ? money(value) : 'Sem cartões vinculados'

export const integratedRows: Row[] = [
  { group: 'Receita PJ', label: 'Situação', cell: m => incomeSourceLabels[m.income.source] ?? m.income.source, shown: true },
  { group: 'Receita PJ', label: 'Competência trabalhada', cell: m => m.income.workedCompetence ? formatMonthYear(`${m.income.workedCompetence}-01`) : '—', shown: true },
  { group: 'Receita PJ', label: 'Dias faturáveis', cell: m => m.income.billableDays === null ? '—' : `${m.income.billableDays} de ${m.income.businessDays} úteis` },
  { group: 'Receita PJ', label: 'Horas × valor/hora', cell: m => m.income.hoursPerDay && m.income.hourlyRate ? `${m.income.hoursPerDay} h × ${money(m.income.hourlyRate)}` : '—' },
  { group: 'Receita PJ', label: 'Receita esperada (bruta)', cell: m => m.income.expectedGross === null ? '—' : money(m.income.expectedGross), shown: true },
  { group: 'Receita PJ', label: 'Recebimento previsto', cell: m => m.income.paymentDate ? formatDate(m.income.paymentDate) : '—', shown: true },
  { group: 'Receita PJ', label: 'Receita realizada na conta', cell: m => money(m.income.realizedIncome), shown: true },
  { group: 'Disponibilidade PJ', label: 'Saldo de abertura', cell: m => money(m.pj.opening) },
  { group: 'Disponibilidade PJ', label: 'Despesas PJ pendentes', cell: m => money(m.pj.pendingExpense), shown: true },
  { group: 'Disponibilidade PJ', label: 'Saldo bancário projetado', cell: m => money(m.pj.closing) },
  { group: 'Disponibilidade PJ', label: 'Reserva de tributos', cell: m => m.pj.taxObligationRegistered && m.pj.taxPaid ? `${money(m.pj.taxReserve)} (pago/cadastrado ${money(m.pj.taxPaid)})` : money(m.pj.taxReserve), shown: true },
  { group: 'Disponibilidade PJ', label: 'Reserva operacional', cell: m => money(m.pj.operationalReserve), shown: true },
  { group: 'Disponibilidade PJ', label: 'Disponível para repasse', cell: m => money(m.pj.available) },
  { group: 'Disponibilidade PJ', label: 'Repasse sugerido (não cadastrado)', cell: m => money(m.pj.suggestedTransfer) },
  { group: 'Transferências PJ → PF', label: 'Prevista', cell: m => money(m.transfers.plannedPjToPf), shown: true },
  { group: 'Transferências PJ → PF', label: 'Realizada', cell: m => money(m.transfers.realizedPjToPf), shown: true },
  { group: 'Transferências PJ → PF', label: 'Projetada pela automação (planejamento)', cell: m => money(m.transfers.autoProjectedPjToPf ?? '0.00') + (m.transfers.dependsOnInferredIncome ? ' (depende de receita inferida)' : ''), shown: true },
  { group: 'Despesas PF', label: 'Fixas pendentes', cell: m => money(m.pf.fixedPending) },
  { group: 'Despesas PF', label: 'Cartões (faturas existentes)', cell: m => money(m.pf.cardsOutstanding), shown: true },
  { group: 'Despesas PF', label: 'Demais compromissos', cell: m => money(m.pf.otherPending) },
  { group: 'Meta de cartões', label: 'Meta mensal (todos os cartões)', cell: m => m.cards.target === null ? 'Sem meta definida' : money(m.cards.target), shown: true },
  { group: 'Meta de cartões', label: 'Consumo realizado (confirmado)', cell: m => cardFigure(m, m.cards.confirmed) },
  { group: 'Meta de cartões', label: 'Parcelas e compras futuras comprometidas', cell: m => cardFigure(m, m.cards.pendingKnown) },
  { group: 'Meta de cartões', label: 'Parcelas estimadas', cell: m => cardFigure(m, m.cards.estimated) },
  { group: 'Meta de cartões', label: 'Consumo projetado', cell: m => cardFigure(m, m.cards.projected), shown: true },
  { group: 'Meta de cartões', label: 'Saldo disponível da meta', cell: m => m.cards.applicable ? plannedMoney(m.cards.remaining) : '—' },
  { group: 'Meta de cartões', label: 'Acima da meta', cell: m => m.cards.applicable && m.cards.excessProjected !== null ? money(m.cards.excessProjected) : '—', shown: true },
  { group: 'Fluxo de caixa PF', label: 'Entradas de caixa', cell: m => money(m.monthlyCash?.pfEntries ?? null), shown: true },
  { group: 'Fluxo de caixa PF', label: 'Despesas de caixa', cell: m => money(m.monthlyCash?.pfExpenses ?? m.pf.exits) },
  { group: 'Fluxo de caixa PF', label: 'Transferências enviadas', cell: m => money(m.monthlyCash?.pfTransfersOut ?? null) },
  { group: 'Fluxo de caixa PF', label: 'Resultado de caixa', cell: m => money(m.monthlyCash?.pfResult ?? null), shown: true },
  { group: 'Conta PF', label: 'Saldo inicial', cell: m => money(m.pf.opening), shown: true },
  { group: 'Conta PF', label: 'Repasses recebidos da PJ', cell: m => money(m.pf.transfersIn), shown: true },
  { group: 'Conta PF', label: 'Saldo final projetado', cell: m => money(m.pf.closing), shown: true },
  { group: 'Cheque especial', label: 'Utilizado na abertura', cell: m => m.overdraft ? money(m.overdraft.usedStart) : 'Indisponível', shown: true },
  { group: 'Cheque especial', label: 'Utilizado no fechamento', cell: m => m.overdraft ? money(m.overdraft.usedEnd) : 'Indisponível', shown: true },
  { group: 'Cheque especial', label: 'Limite disponível', cell: m => m.overdraft ? plannedMoney(m.overdraft.available) : 'Indisponível', shown: true },
  { group: 'Cheque especial', label: 'Excesso sobre o limite', cell: m => m.overdraft ? money(m.overdraft.excess) : 'Indisponível' },
  { group: 'Cheque especial', label: 'Recuperação no mês', cell: m => m.overdraft ? money(m.overdraft.recovery) : 'Indisponível', shown: true },
  { group: 'Cheque especial', label: 'Meta', cell: m => m.overdraft?.target ? `${money(m.overdraft.target)} · ${overdraftStateLabels[m.overdraft.targetState]}` : '—' },
  { group: 'Cheque especial', label: 'Atingimento da meta', cell: m => m.overdraft ? percent(m.overdraft.achievementPercent) : '—' },
  { group: 'Qualidade', label: 'Cobertura da projeção', cell: m => m.complete ? 'Completa' : 'Parcial' },
]

export const integratedNote = 'A meta de cartões é meta de consumo (competência da fatura), compartilhada por todos os cartões: não é fatura prevista nem débito. Ajuste a meta no Orçamento ("Todos os cartões").'
