import { describe, expect, it } from 'vitest'
import { exitHeadline, outlookPremises, type ReadyOutlook } from './outlookText'

const outlook = (known: string | null, targets: string | null | undefined, over: Partial<ReadyOutlook> = {}): ReadyOutlook => ({
  accountId: 'a', horizonMonths: 12, known: { exitMonth: known, deepestMonth: '2027-01', deepestUsed: '1000.00' },
  targets: targets === undefined ? null : { exitMonth: targets, deepestMonth: '2027-02', deepestUsed: '2000.00' },
  targetsState: targets === undefined ? 'NotDefined' : 'Applied', monthsWithoutTargets: [], charges: null, chargesIncluded: true, ...over,
})

describe('saída do cheque especial em palavras (FINUX-43)', () => {
  it.each([
    ['faixa no mesmo ano', outlook('2027-05', '2027-08'), 'Entre maio e agosto de 2027', 'Saída prevista do cheque especial, conforme seus gastos'],
    ['faixa que vira o ano', outlook('2026-12', '2027-03'), 'Entre dezembro de 2026 e março de 2027', 'Saída prevista do cheque especial, conforme seus gastos'],
    ['mesma data nos dois cenários', outlook('2027-05', '2027-05'), 'Maio de 2027', 'Saída prevista do cheque especial, mesmo gastando até as metas'],
    ['gastando até as metas não sai', outlook('2027-05', null), 'A partir de maio de 2027', 'Saída prevista do cheque especial, mas sem saída nos próximos 12 meses se gastar até as metas'],
    ['sem metas', outlook('2027-05', undefined), 'Maio de 2027', 'Saída prevista do cheque especial, considerando só o já conhecido'],
    ['sem saída no horizonte', outlook(null, null), 'Sem saída prevista', 'A conta segue no cheque especial nos próximos 12 meses'],
  ])('%s', (_case, value, title, detail) => {
    expect(exitHeadline(value)).toEqual({ title, detail, hasExit: title !== 'Sem saída prevista' })
  })

  it('as premissas dizem o que falta: metas, taxa e de qual conta são as metas', () => {
    expect(outlookPremises(outlook('2027-05', undefined, { chargesIncluded: false })).join(' ')).toMatch(/Faltam metas de gastos.*Juros e IOF não estão incluídos: falta a taxa/)
    expect(outlookPremises(outlook('2027-05', undefined, { targetsState: 'OtherAccount' })).join(' ')).toContain('valem para a conta PF principal')
    expect(outlookPremises(outlook('2027-05', '2027-08')).slice(-2)).toEqual(['Os gastos até as metas são distribuídos pelos dias do mês; os dos cartões pesam no vencimento da fatura.',
      'Os juros e o IOF desses gastos estão incluídos e contam dentro da meta, como no orçamento.'])
    expect(outlookPremises(outlook('2027-05', '2027-08', { monthsWithoutTargets: ['2027-03', '2027-04'] })).join(' ')).toContain('Metas incompletas em mar/27, abr/27')
  })
})
