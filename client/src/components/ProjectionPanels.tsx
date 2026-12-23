import { Fragment, type ReactNode } from 'react'
import type { ProjectionMonth } from '../api/projection'
import type { IntegratedMonth, PlanMonth, RiskLevel } from '../api/monthlyPlan'
import { formatMonthYear } from '../dates'
import { formatDate, isNegativeDecimal } from '../money'
import { explainReasons } from './dataQualityText'
import { integratedNote, integratedRows } from './integratedRows'
import { coverageLabels, incomeSourceLabels, money, periodLabels, plannedMoney, riskLabels, riskReasonText } from './monthlyPlanText'
import { shortMonth } from './overview/overviewText'
import type { ProjectionRow } from './projectionText'
import { Tag } from './ui/Tag'

/** Valor da API com tom: negativo, positivo ou indisponível (nulo nunca é R$ 0,00). */
export function Amount({ value, signed = false }: { value: string | null; signed?: boolean }) {
  const tone = value === null ? 'unavailable' : isNegativeDecimal(value) ? 'negative' : signed && /[1-9]/.test(value) ? 'positive' : 'neutral'
  return <span className={`proj-amount proj-amount--${tone}`}>{money(value)}</span>
}

const overdraftValue = (month: ProjectionMonth, pick: (value: NonNullable<ProjectionMonth['overdraft']>) => string | null) => month.overdraft ? pick(month.overdraft) : null

export const RiskBadge = ({ risk }: { risk: RiskLevel }) => <span className={`monthly-plan__risk monthly-plan__risk--${risk}`}>{riskLabels[risk]}</span>

/**
 * Tabela única da projeção (FINUX-58): um mês por linha, no cenário escolhido. O mês abre o detalhe logo abaixo da própria linha; são os mesmos valores do gráfico, em texto.
 */
export function ProjectionMonths({ months, detail, selected, onSelect }: { months: ProjectionRow[]; detail: (competence: string) => ReactNode; selected: string | null; onSelect: (competence: string | null) => void }) {
  const risk = months.some(month => month.risk !== null) // o risco é o do cenário já conhecido
  return <table className="proj-months">
    <caption className="sr-only">Resultado, saldo final, cheque especial usado e risco em cada mês. Abra um mês para ver o detalhe.</caption>
    <thead><tr><th scope="col">Mês</th><th scope="col">Resultado</th><th scope="col">Saldo final</th><th scope="col" className="proj-months__wide">Cheque especial usado</th>{risk && <th scope="col" className="proj-months__wide">Risco</th>}</tr></thead>
    <tbody>{months.map(month => { const open = month.competence === selected; const name = formatMonthYear(`${month.competence}-01`)
      return <Fragment key={month.competence}>
        <tr className={open ? 'proj-months__row proj-months__row--open' : 'proj-months__row'}>
          <th scope="row"><button type="button" aria-expanded={open} aria-label={name} onClick={() => onSelect(open ? null : month.competence)}>{shortMonth(month.competence)}</button></th>
          <td><Amount value={month.result} signed /></td>
          <td><Amount value={month.closing} /></td>
          <td className="proj-months__wide"><Amount value={month.used} /></td>
          {risk && <td className="proj-months__wide">{month.risk && <RiskBadge risk={month.risk} />}</td>}
        </tr>
        {open && <tr className="proj-months__detail"><td colSpan={risk ? 5 : 4}>{detail(month.competence)}</td></tr>}
      </Fragment> })}</tbody>
  </table>
}

type Row = { label: string; cell: (month: ProjectionMonth) => ReactNode }
type Section = { title: string; rows: Row[]; footnote?: string }

const cash = (pick: (month: ProjectionMonth) => string | null, signed = false) => (month: ProjectionMonth) => <Amount value={pick(month)} signed={signed} />
const text = (pick: (month: ProjectionMonth) => string) => (month: ProjectionMonth) => pick(month)

const sections: Section[] = [
  { title: 'Receita PJ', rows: [
    { label: 'Competência trabalhada', cell: text(m => m.income.workedCompetence ? formatMonthYear(`${m.income.workedCompetence}-01`) : '—') },
    { label: 'Receita esperada (bruta)', cell: cash(m => m.income.expectedGross ?? null) },
    { label: 'Receita recebida na conta', cell: cash(m => m.income.realizedIncome) },
    { label: 'Situação da receita', cell: text(m => (incomeSourceLabels[m.income.source] ?? m.income.source) + (m.income.inferred ? ' · inferida' : '')) },
    { label: 'Recebimento previsto', cell: text(m => m.income.paymentDate ? formatDate(m.income.paymentDate) : '—') },
    { label: 'Despesas PJ pendentes', cell: cash(m => m.pj.pendingExpense) },
    { label: 'Reserva de tributos', cell: m => m.pj.taxObligationRegistered && m.pj.taxPaid ? <>{<Amount value={m.pj.taxReserve} />} (pago/cadastrado {money(m.pj.taxPaid)})</> : <Amount value={m.pj.taxReserve} /> },
    { label: 'Reserva operacional', cell: cash(m => m.pj.operationalReserve) },
    { label: 'Repasse PJ → PF projetado', cell: m => <>{money(m.transfers.autoProjectedPjToPf ?? '0.00')}{m.transfers.dependsOnInferredIncome ? ' (depende de receita inferida)' : ''}</> },
    { label: 'Repasse PJ → PF previsto', cell: cash(m => m.transfers.plannedPjToPf) },
    { label: 'Repasse PJ → PF realizado', cell: cash(m => m.transfers.realizedPjToPf) },
  ] },
  { title: 'Orçamento PF', footnote: 'Consumo no cartão é orçamento da competência da fatura; ele só sai da conta no vencimento. A provisão de alimentação (diferença ainda não reconhecida na fatura) está na linha da provisão, que no cenário até as metas também traz o gasto ainda livre.', rows: [
    { label: 'Despesas fora dos cartões', cell: cash(m => m.pf.outsideCardsExpenses) },
    { label: 'Ainda livre até a meta, fora dos cartões', cell: cash(m => m.pf.outsideCardsComplement) },
    { label: 'Consumo dos cartões', cell: cash(m => m.pf.cardConsumption) },
    { label: 'Provisão de alimentação e gasto ainda livre até a meta dos cartões', cell: cash(m => m.pf.cardConsumptionComplement) },
    { label: 'Meta dos cartões', cell: cash(m => m.budget.cardTarget) },
    { label: 'Cartões projetados', cell: cash(m => m.budget.cardProjected) },
    { label: 'Margem dos cartões', cell: cash(m => m.budget.cardMargin) },
    { label: 'Excesso nos cartões', cell: cash(m => m.budget.cardExcess) },
    { label: 'Meta fora dos cartões', cell: cash(m => m.budget.outsideTarget) },
    { label: 'Fora dos cartões projetado', cell: cash(m => m.budget.outsideProjected) },
    { label: 'Margem fora dos cartões', cell: cash(m => m.budget.outsideMargin) },
    { label: 'Excesso fora dos cartões', cell: cash(m => m.budget.outsideExcess) },
  ] },
  { title: 'Fluxo de caixa PF', footnote: 'Só o pagamento da fatura sai do caixa; o consumo do cartão não é desembolso bancário.', rows: [
    { label: 'Saldo inicial', cell: cash(m => m.pf.opening) },
    { label: 'Entradas', cell: cash(m => m.pf.entries) },
    { label: 'Repasses recebidos da PJ', cell: cash(m => m.pf.transfersIn) },
    { label: 'Desembolsos fora dos cartões', cell: cash(m => m.pf.outsideCardsExpenses) },
    { label: 'Ainda livre até a meta, fora dos cartões', cell: cash(m => m.pf.outsideCardsComplement) },
    { label: 'Juros e IOF do uso a mais do limite, além da meta', cell: cash(m => m.pf.extraOverdraftCharges ?? '0.00') },
    { label: 'Pagamentos de faturas', cell: cash(m => m.pf.cardPaymentsInCash) },
    { label: 'Resultado do mês', cell: cash(m => m.pf.result, true) },
    { label: 'Saldo final', cell: cash(m => m.pf.closing) },
  ] },
  { title: 'Cheque especial', rows: [
    { label: 'Limite contratado', cell: m => <Amount value={overdraftValue(m, value => value.limit)} /> },
    { label: 'Utilização na abertura', cell: m => <Amount value={overdraftValue(m, value => value.usedStart)} /> },
    { label: 'Utilização no fechamento', cell: m => <Amount value={overdraftValue(m, value => value.usedEnd)} /> },
    { label: 'Limite disponível', cell: m => <Amount value={overdraftValue(m, value => value.available)} /> },
    { label: 'Recuperação mensal', cell: m => <Amount value={overdraftValue(m, value => value.monthlyRecovery)} signed /> },
    { label: 'Recuperação acumulada', cell: m => <Amount value={overdraftValue(m, value => value.cumulativeRecovery)} signed /> },
    { label: 'Saldo positivo', cell: m => <Amount value={overdraftValue(m, value => value.positiveBalance)} signed /> },
  ] },
]

/** Indicadores do limite no mês: o resto do detalhe fica recolhido por assunto. */
const summary: Row[] = [
  { label: 'Saldo final PF do mês', cell: cash(m => m.pf.closing) },
  { label: 'Limite do cheque especial utilizado', cell: m => <Amount value={overdraftValue(m, value => value.usedEnd)} /> },
  { label: 'Recuperação mensal do limite', cell: m => <Amount value={overdraftValue(m, value => value.monthlyRecovery)} signed /> },
  { label: 'Recuperação acumulada', cell: m => <Amount value={overdraftValue(m, value => value.cumulativeRecovery)} signed /> },
]

const planRows: { label: string; cell: (month: PlanMonth) => string }[] = [
  { label: 'Receitas planejadas', cell: m => plannedMoney(m.plannedIncome) },
  { label: 'Receitas projetadas', cell: m => money(m.projectedIncome) },
  { label: 'Receitas realizadas', cell: m => money(m.realizedIncome) },
  { label: 'Despesas planejadas', cell: m => plannedMoney(m.plannedExpense) },
  { label: 'Despesas projetadas', cell: m => money(m.projectedExpense) },
  { label: 'Despesas realizadas', cell: m => money(m.realizedExpense) },
  { label: 'Resultado planejado', cell: m => plannedMoney(m.plannedResult) },
  { label: 'Resultado projetado', cell: m => money(m.projectedResult) },
  { label: 'Resultado realizado', cell: m => money(m.realizedResult) },
  { label: 'Obrigações conhecidas no mês', cell: m => money(m.knownObligations) },
  { label: 'Cobertura das obrigações cadastradas', cell: m => coverageLabels[m.coverage.obligationsCoverage] },
  { label: 'Cobertura dos dados', cell: m => m.coverage.dataComplete ? 'Completa' : 'Parcial' },
]

const planSummary: { label: string; cell: (month: PlanMonth) => ReactNode }[] = [
  { label: 'Saldo no fim do mês', cell: m => <Amount value={m.closingBalance} /> },
  { label: 'Menor saldo projetado no mês', cell: m => <Amount value={m.minimumProjectedBalance} /> },
]

const Rows = <T,>({ rows, month }: { rows: readonly { label: string; cell: (month: T) => ReactNode }[]; month: T }) =>
  <dl className="proj-rows">{rows.map(row => <div key={row.label}><dt>{row.label}</dt><dd>{row.cell(month)}</dd></div>)}</dl>

/** Risco do mês, com o motivo e a conta que o decidiu; vale para o que já é conhecido. */
function MonthRisk({ plan }: { plan: PlanMonth }) {
  const reasons = plan.riskReasons.map(reason => riskReasonText[reason]).filter(Boolean).join(' ')
  return <p className="proj-risk"><RiskBadge risk={plan.risk} /> <span>{reasons ? <><strong>Risco do mês.</strong> {reasons}</> : 'Nada sinaliza risco neste mês.'}{plan.coverage.accountName ? ` Conta: ${plan.coverage.accountName}.` : ''}</span></p>
}

const PlanBlock = ({ plan }: { plan: PlanMonth }) => <details><summary>Planejado, projetado e realizado</summary>
  <Rows rows={planRows} month={plan} />
  {plan.coverage.reasons.length > 0 && <p className="meta">Dado parcial. {explainReasons(plan.coverage.reasons).join(' ')}</p>}
  <p className="meta">Aqui a compra no cartão conta no mês da fatura, como no Orçamento. O resultado da tabela é a variação do saldo da conta.</p>
</details>

/** Composição das contas PJ e PF no mês. No detalhe da conta PF, só o que as outras seções ainda não mostram. */
const IntegratedBlock = ({ month, all }: { month: IntegratedMonth; all: boolean }) => <details><summary>Mais sobre as contas PJ e PF</summary>
  <Rows rows={integratedRows.filter(row => all || !row.shown).map(row => ({ label: `${row.group} · ${row.label}`, cell: row.cell }))} month={month} />
  <p className="meta">{integratedNote}</p>
</details>

const DetailTitle = ({ competence, periodKind, partial }: { competence: string; periodKind: ProjectionMonth['periodKind']; partial: boolean }) =>
  <p className="proj-detail__title"><strong>{formatMonthYear(`${competence}-01`)}</strong> <span className="meta">{periodLabels[periodKind]}</span> {partial && <Tag tone="warning">Projeção parcial</Tag>}</p>

/** Leva ao calendário do mês, na conta mostrada. */
const AgendaLink = ({ competence, onOpen }: { competence: string; onOpen: (competence: string) => void }) =>
  <button type="button" className="button--link proj-detail__link" onClick={() => onOpen(competence)}>Abrir a Agenda deste mês</button>

/** Detalhe de um mês da conta PF, no cenário escolhido. Os valores são os da API. `plan` e `integrated` só existem no cenário já conhecido. */
export function ProjectionDetail({ month, plan, integrated, entries, onOpenAgenda }: { month: ProjectionMonth; plan?: PlanMonth; integrated?: IntegratedMonth; entries?: ReactNode; onOpenAgenda?: (competence: string) => void }) {
  return <section className="proj-detail" aria-label={`Detalhe de ${formatMonthYear(`${month.competence}-01`)}`}>
    <DetailTitle competence={month.competence} periodKind={month.periodKind} partial={!month.complete} />
    {plan && <MonthRisk plan={plan} />}
    <Rows rows={summary} month={month} />
    {month.overdraft === null && <p className="meta">Sem saldo ou limite de cheque especial conhecido para este mês: os indicadores do limite estão indisponíveis.</p>}
    {month.overdraft && isNegativeDecimal(month.overdraft.monthlyRecovery) && <p className="proj-worse" role="note">A utilização do limite aumentou neste mês.</p>}
    {onOpenAgenda && <AgendaLink competence={month.competence} onOpen={onOpenAgenda} />}
    {entries}
    {plan && <PlanBlock plan={plan} />}
    {sections.map(section => <details key={section.title}><summary>{section.title}</summary>
      <Rows rows={section.rows} month={month} />
      {section.footnote && <p className="meta">{section.footnote}</p>}
    </details>)}
    {integrated && <IntegratedBlock month={integrated} all={false} />}
  </section>
}

/** Detalhe de um mês de outra conta ou de todas somadas. */
export function PlanDetail({ plan, integrated, entries, onOpenAgenda }: { plan: PlanMonth; integrated?: IntegratedMonth; entries?: ReactNode; onOpenAgenda?: (competence: string) => void }) {
  return <section className="proj-detail" aria-label={`Detalhe de ${formatMonthYear(`${plan.competence}-01`)}`}>
    <DetailTitle competence={plan.competence} periodKind={plan.periodKind} partial={!plan.coverage.dataComplete} />
    <MonthRisk plan={plan} />
    <Rows rows={planSummary} month={plan} />
    {onOpenAgenda && <AgendaLink competence={plan.competence} onOpen={onOpenAgenda} />}
    {entries}
    <PlanBlock plan={plan} />
    {integrated && <IntegratedBlock month={integrated} all />}
  </section>
}
