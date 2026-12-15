// @vitest-environment node
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { describe, expect, it } from 'vitest'

// FINUX-31 — contrato da composição responsiva da Visão Geral (ver docs/FINUX-28-33-design-system.md).
const src = (relative: string) => readFileSync(join(process.cwd(), 'src', relative), 'utf8')
const css = src('Overview.css')
const overview = src('components/overview/Overview.tsx')
const alerts = src('components/overview/OverviewAlerts.tsx')
const priority = src('components/overview/priorityItems.ts')
const shell = src('components/AppShell.tsx')

describe('Composição responsiva da Visão Geral', () => {
  it('desktop: resumo e próximas ações na primeira faixa, lado a lado a partir de 62 rem de contêiner', () => {
    expect(overview).toMatch(/ov-dashboard-lead[\s\S]*<OverviewSummary[\s\S]*<OverviewAlerts/)
    expect(css).toMatch(/@container ov \(min-width: 62rem\)\s*\{\s*\.ov-dashboard-lead \{ grid-template-columns: minmax\(0, 2\.6fr\) minmax\(0, 1fr\)/)
  })

  it('mobile: competência e escopo no topo, no máximo dois alertas iniciais e detalhes sob demanda', () => {
    expect(overview.indexOf('ov-filters')).toBeLessThan(overview.indexOf('ov-dashboard-lead'))
    // No máximo dois avisos na página (V2); a lista completa fica no sino do cabeçalho.
    expect(priority).toContain('VISIBLE_ITEMS = 2')
    expect(alerts).toContain('visibleItems(items, false)')
    expect(overview).toMatch(/<details className="ov-details ov-more"><summary>Consultar fluxo de caixa PF e PJ/)
  })

  it('mobile: navegação inferior com um atalho por área', () => {
    expect(shell).toContain('app-bottom-nav')
  })
})
