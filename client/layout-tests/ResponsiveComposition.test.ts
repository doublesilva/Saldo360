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
  it('desktop: indicadores na largura toda, evolução do saldo com 2/3 ao lado da recuperação e três blocos na faixa seguinte; no celular as ações vêm logo após o resumo do mês', () => {
    // FINUX-35: no celular, o "Hoje" recolhido, o resumo e as ações; no desktop as ações fecham a faixa dos indicadores.
    expect(overview).toMatch(/<OverviewToday[\s\S]*ov-dashboard-lead[\s\S]*<OverviewSummary[\s\S]*\{compact && actions\}[\s\S]*<OverviewBalanceTrend[\s\S]*\{!compact && actions\}/)
    expect(css).toMatch(/@container ov \(min-width: 62rem\)\s*\{\s*\.ov-dashboard-lead \{ grid-template-columns: repeat\(6, minmax\(0, 1fr\)\)/)
    expect(css).toMatch(/\.ov-dashboard-lead > \.ov-trend \{ grid-column: span 4/)
    expect(css).toMatch(/\.ov-dashboard-lead \.financial-amount \{ white-space: nowrap/)
  })

  it('mobile: competência e escopo no topo, no máximo dois alertas iniciais e detalhes sob demanda', () => {
    expect(overview.indexOf('ov-filters')).toBeLessThan(overview.indexOf('ov-dashboard-lead'))
    // No máximo dois avisos na página (V2); a lista completa fica no sino do cabeçalho.
    expect(priority).toContain('VISIBLE_ITEMS = 2')
    expect(alerts).toContain('visibleItems(items.filter(item => !covered.includes(item.key)), false)')
    expect(overview).toMatch(/<details className="ov-details ov-more"><summary>Consultar fluxo de caixa PF e PJ/)
  })

  it('mobile: navegação inferior com um atalho por área', () => {
    expect(shell).toContain('app-bottom-nav')
  })

  it('desktop: nenhuma tela limita a largura do aplicativo inteiro; o limite é só o do conteúdo', () => {
    // FINUX-53: a Agenda aberta estreitava a página toda, com uma faixa vazia à direita.
    for (const file of ['App.css', 'AppShell.css', 'InternalPages.css']) expect(src(file)).not.toMatch(/\.page:has\(/)
    expect(src('AppShell.css')).toMatch(/\.app-content \{ max-width: 100rem;/)
  })

  it('mobile: em página curta a navegação inferior fica embaixo da tela, e não logo após o conteúdo', () => {
    const shellCss = src('AppShell.css')
    expect(shellCss).toMatch(/\.app-shell__main \{ display: flex; flex-direction: column; min-height: 100vh;/)
    expect(shellCss).toMatch(/\.app-shell__main > \.app-content \{ flex: 1 0 auto; width: 100%; \}/)
  })
})
