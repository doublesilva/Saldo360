// @vitest-environment node
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { describe, expect, it } from 'vitest'

/** FINUX-07: contrato entre os motivos de cobertura do servidor e os textos da tela. Código novo no servidor sem texto quebra aqui, não aparece mudo para o usuário. */
const server = (file: string) => readFileSync(join(process.cwd(), '../src/Saldo360.Application', file), 'utf8')
const texts = readFileSync(join(process.cwd(), 'src/components/dataQualityText.ts'), 'utf8')
const constants = (source: string, className: string) => {
  const start = source.indexOf(`static class ${className}\r\n`) >= 0 ? source.indexOf(`static class ${className}\r\n`) : source.indexOf(`static class ${className}\n`)
  const body = source.slice(start).split(/\n\s*\}/)[0]
  return [...body.matchAll(/const string \w+ = "(\w+)"/g)].map(match => match[1])
}

describe('motivos de cobertura do servidor', () => {
  it('todos têm texto na tela', () => {
    const groups = [
      constants(server('CreditCards/Projection/CardProjectionModels.cs'), 'CardCoverageReasons'),
      constants(server('Dashboard/PlanActual/PlanActualCalculator.cs'), 'Reasons'),
      constants(server('MonthlyPlan/MonthlyPlanCalculator.cs'), 'CoverageReasons'),
    ]
    for (const group of groups) expect(group.length).toBeGreaterThan(5)
    // Sem cartão não há o que medir (o bloco nem aparece) e plano parcial não é mais emitido: não são motivos de dado parcial.
    const missing = groups.flat().filter(code => !['NoCards', 'PartialPlan'].includes(code) && !new RegExp(`^  ${code}: '`, 'm').test(texts))
    expect(missing).toEqual([])
  })
})
