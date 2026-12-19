import type { OverdraftOutlook, OverdraftScenario } from '../../api/monthlyPlan'
import { money, monthTitle, shortMonth } from './overviewText'

/** Saída do cheque especial já com uso previsto no cenário conhecido: só assim há o que mostrar. */
export type ReadyOutlook = OverdraftOutlook & { known: OverdraftScenario }

const month = (competence: string) => monthTitle(competence).toLowerCase()
/** "maio e agosto de 2027"; em anos diferentes, os dois por extenso. */
const between = (from: string, to: string) => `entre ${from.slice(0, 4) === to.slice(0, 4) ? month(from).replace(/ de \d{4}$/, '') : month(from)} e ${month(to)}`
const upper = (text: string) => text.charAt(0).toUpperCase() + text.slice(1)

/** A saída em palavras. `when` nulo = sem saída no horizonte nem no melhor caso; `premise` diz de que a data depende. */
function exit({ known, targets, horizonMonths }: ReadyOutlook): { when: string | null; premise: string } {
  if (known.exitMonth === null) return { when: null, premise: `a conta segue no cheque especial nos próximos ${horizonMonths} meses` }
  if (targets === null) return { when: month(known.exitMonth), premise: 'considerando só o já conhecido' }
  if (targets.exitMonth === null) return { when: `a partir de ${month(known.exitMonth)}`, premise: `mas sem saída nos próximos ${horizonMonths} meses se gastar até as metas` }
  return targets.exitMonth === known.exitMonth ? { when: month(known.exitMonth), premise: 'mesmo gastando até as metas' }
    : { when: between(known.exitMonth, targets.exitMonth), premise: 'conforme seus gastos' }
}

export function exitHeadline(outlook: ReadyOutlook): { title: string; detail: string; hasExit: boolean } {
  const { when, premise } = exit(outlook)
  return when === null ? { title: 'Sem saída prevista', detail: upper(premise), hasExit: false } : { title: upper(when), detail: `Saída prevista do cheque especial, ${premise}`, hasExit: true }
}

/** A mesma resposta em meia frase, para o bloco "Hoje". */
export function exitSentence(outlook: ReadyOutlook): string {
  const { when, premise } = exit(outlook)
  if (when === null) return `sem saída prevista nos próximos ${outlook.horizonMonths} meses`
  return `saída prevista ${/^(entre|a partir)/.test(when) ? '' : 'em '}${when}, ${premise}`
}

const scenario = (label: string, { exitMonth, deepestMonth, deepestUsed }: OverdraftScenario, horizon: number) =>
  `${label}: ${exitMonth ? `saída em ${month(exitMonth)}` : `sem saída em ${horizon} meses`}; maior uso de ${money(deepestUsed)} em ${shortMonth(deepestMonth)}.`

/** De que a previsão depende, do cenário ao que ficou de fora. */
export function outlookPremises(outlook: ReadyOutlook): string[] {
  const { known, targets, targetsState, monthsWithoutTargets, horizonMonths, chargesIncluded } = outlook
  return [
    scenario('Só com o já conhecido', known, horizonMonths),
    ...(targets ? [scenario('Gastando até as metas do orçamento', targets, horizonMonths)] : []),
    ...(targetsState === 'NotDefined' ? ['Faltam metas de gastos (total e cartões): novos gastos adiam a saída.'] : []),
    ...(targetsState === 'OtherAccount' ? ['As metas do orçamento valem para a conta PF principal: aqui, novos gastos não são estimados.'] : []),
    ...(targets && monthsWithoutTargets.length > 0 ? [`Metas incompletas em ${monthsWithoutTargets.map(shortMonth).join(', ')}: parte dos novos gastos desses meses não é estimada.`] : []),
    'A saída é o primeiro mês sem usar o limite em nenhum dia, sem voltar a usá-lo depois.',
    ...(!chargesIncluded ? ['Juros e IOF não estão incluídos: falta a taxa do cheque especial em Contas.']
      : targets ? ['Os juros e o IOF dos gastos até as metas não estão incluídos: a saída pode ser mais tarde.'] : []),
  ]
}
