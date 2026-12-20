import { describe, expect, it } from 'vitest'
import { dataReasonText, explainByMonth, explainReasons, withoutPlanReasons } from './dataQualityText'

describe('motivos de dado parcial', () => {
  it('todo texto diz a causa e o efeito no valor', () => {
    for (const [code, text] of Object.entries(dataReasonText)) expect(text, code).toMatch(/[:;.] .+\.$/)
  })

  it('troca o aviso genérico pelo específico e não repete nem mostra código', () => {
    expect(explainReasons(['CardCoverageIncomplete', 'Cards:AwaitingBankBill', 'AwaitingBankBill', 'CodigoNovo'])).toEqual([dataReasonText.AwaitingBankBill])
    expect(explainReasons(['PlanPartial', 'PartialPeriod'])).toEqual([dataReasonText.PartialPeriod])
    expect(explainReasons(['PlanPartial'])).toEqual([dataReasonText.PlanPartial])
    expect(explainReasons(['ProjectionUnavailable:BeforeOpeningBalanceDate'])).toEqual([dataReasonText.BeforeOpeningBalanceDate])
    expect(explainReasons(['PartialMonthFrom:2026-11-10'])).toEqual([dataReasonText.PartialMonthFrom])
  })

  it('separa a falta de planejado da falta de dado', () => {
    expect(withoutPlanReasons(['PlanNotDefined', 'PartialPeriod', 'PlannedBaseIncomplete'])).toEqual(['PartialPeriod'])
  })

  it('diz os meses que cada motivo afeta; sem os meses quando vale para todos', () => {
    const months = [{ competence: '2026-12', reasons: ['WeakSchedule'] }, { competence: '2027-01', reasons: ['WeakSchedule', 'AwaitingBankBill'] }]
    expect(explainByMonth(months)).toEqual([dataReasonText.WeakSchedule, `jan/27 · ${dataReasonText.AwaitingBankBill}`])
  })
})
