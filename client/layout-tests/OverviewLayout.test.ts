// @vitest-environment node
import { existsSync, readdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
import { describe, expect, it } from 'vitest'

/** Contrato visual e financeiro da Visão Geral (dashboard Folio): lê os arquivos-fonte, pois o jsdom não calcula layout nem mede overflow. */
const src = (relative: string) => readFileSync(join(process.cwd(), 'src', relative), 'utf8')
const css = src('Overview.css')
const overviewDir = join(process.cwd(), 'src', 'components', 'overview')
const overviewFiles = readdirSync(overviewDir).filter(file => /\.(tsx?|ts)$/.test(file) && !/\.test\.|Fixtures/.test(file))

describe('Responsividade da Visão Geral', () => {
  it('usa grades fluidas e permite encolher: nada de larguras fixas nem rolagem horizontal da página', () => {
    expect(css).toMatch(/\.ov\s*\{[^}]*min-width:\s*0/)
    expect(css).toContain('minmax(0, 1fr)')
    expect(css).not.toMatch(/overflow-x:\s*scroll/)
    expect(css).not.toMatch(/[^-](?:min-|max-)?width:\s*\d+px\s*;/)
    // Rolagem horizontal só dentro da tabela de valores do gráfico.
    expect(css).toMatch(/\.ov-table-wrap\s*\{[^}]*overflow-x:\s*auto/)
  })

  it('o layout acompanha a largura real do conteúdo ao lado do menu (container), como no Folio: corpo e coluna de apoio no desktop, uma coluna no tablet e no celular', () => {
    expect(css).toMatch(/\.ov\s*\{[^}]*container:\s*ov \/ inline-size/)
    // Topo (T14.3): no desktop o resultado e a composição ocupam a coluna principal e o saldo/cheque especial fica ao lado; no celular é uma coluna na ordem A, B, C.
    expect(css).toMatch(/\.ov-top\s*\{[^}]*grid-template-columns:\s*minmax\(0, 1fr\)/)
    expect(css).toMatch(/@container ov \(min-width: 62rem\)\s*\{[^@]*\.ov-top\s*\{\s*grid-template-columns:\s*minmax\(0, 1\.75fr\) minmax\(0, 1fr\);\s*grid-template-areas:\s*'result balance' 'composition balance'/)
    expect(css).toMatch(/@container ov \(min-width: 62rem\)\s*\{[^@]*\.ov-grid\s*\{\s*grid-template-columns:\s*minmax\(0, 2\.6fr\) minmax\(0, 1fr\)/)
    expect(css).toMatch(/@container ov \(min-width: 40rem\)\s*\{[^@]*\.ov-result__kpis\s*\{\s*grid-template-columns:\s*repeat\(4, minmax\(0, 1fr\)\)/)
    expect(css).toMatch(/\.ov-result__kpis\s*\{[^}]*grid-template-columns:\s*repeat\(2, minmax\(0, 1fr\)\)/)
    // Orçamento mensal (com as categorias dentro da Meta total): largura total e altura natural (sem altura fixa nem esticar).
    expect(css).toMatch(/\.ov-budget-area\s*\{[^}]*grid-template-columns:\s*minmax\(0, 1fr\);[^}]*gap:\s*1\.5rem;[^}]*align-items:\s*start/)
    expect(css).toMatch(/\.ov-budget-area > \.ov-card\s*\{[^}]*width:\s*100%;[^}]*height:\s*auto;[^}]*align-self:\s*start/)
    expect(css).not.toMatch(/\.ov-budget-area[^{]*\{[^}]*(?:stretch|[^-]height:\s*\d)/)
    expect(css).not.toMatch(/@container[^{]*\{[^@]*\.ov-budget-area/)
    // Em larguras estreitas a tabela de lançamentos esconde Categoria e Conta e as mostra sob a descrição.
    expect(css).toMatch(/@container ovrecent \(max-width: 34rem\)\s*\{\s*\.ov-recent__table \.ov-wide\s*\{\s*display:\s*none/)
    // No celular cada lançamento é um bloco (sem largura mínima de tabela): descrição quebra e o valor completo ocupa linha própria, sem rolagem horizontal da página.
    expect(css).toMatch(/@container ovrecent \(max-width: 34rem\)\s*\{[^@]*\.ov-recent__table, \.ov-recent__table tbody\s*\{\s*display:\s*block/)
    expect(css).toMatch(/\.ov-recent__table tr\s*\{\s*display:\s*grid;\s*grid-template-columns:\s*2\.75rem minmax\(0, 1fr\)/)
    expect(css).toMatch(/\.ov-recent__table td\.ov-num\s*\{[^}]*white-space:\s*normal/)
    expect(css).not.toMatch(/position:\s*sticky/)
  })

  it('usa os papéis semânticos compartilhados e mantém números monoespaçados', () => {
    for (const token of ['--ov-card: var(--surface)', '--ov-fg: var(--text)', '--ov-border: var(--border)', '--ov-primary: var(--accent)', '--ov-danger: var(--fail)', '--ov-radius: var(--radius-panel)']) expect(css).toContain(token)
    expect(css).toMatch(/\.ov-mono\s*\{[^}]*font-family:\s*var\(--ov-mono\)/)
    expect(css).not.toMatch(/^:root/m)
    // As etiquetas são o componente Tag (global); no dashboard só trocam para as cores do próprio painel.
    expect(css).toMatch(/^\.ov \.tag\s*\{/m); expect(css).not.toMatch(/\.ov-tag\b/); expect(css).toMatch(/^\.ov-stale\s*\{/m)
  })

  it('últimos lançamentos medem a própria largura (no celular ficam fora da coluna principal) e a escolha de categoria não alarga a tabela', () => {
    expect(css).toMatch(/\.ov-recent\s*\{[^}]*container:\s*ovrecent \/ inline-size/)
    expect(src('components/overview/OverviewLists.tsx')).toMatch(/className="ov-card ov-recent"/)
    expect(css).toMatch(/\.ov-classify \.category-select\s*\{[^}]*width:\s*11rem[^}]*max-width:\s*100%/)
  })

  it('nenhum texto abaixo de 12px e alvos de toque de 44px no celular', () => {
    expect(css).not.toMatch(/font-size:\s*0?\.[0-6]\d*rem/)
    expect(css).toMatch(/@media \(max-width: 42rem\)\s*\{[^}]*\.ov button[^{]*\{\s*min-height:\s*2\.75rem/)
  })

  it('nenhum valor é truncado com reticências; o texto quebra de linha', () => {
    expect(css).not.toContain('text-overflow: ellipsis')
    expect(css).toContain('overflow-wrap: anywhere')
  })
})

describe('Composição Folio', () => {
  it('coloca os quatro níveis do painel no topo, o selo de qualidade no cabeçalho e as conferências no nível Investigar, no fim', () => {
    const page = src('components/overview/Overview.tsx')
    const view = page.slice(page.indexOf('<div className="ov">'))
    const inOrder = (text: string, tags: string[]) => {
      const order = tags.map(tag => text.indexOf(tag))
      expect(order.every(index => index >= 0)).toBe(true)
      expect([...order].sort((a, b) => a - b)).toEqual(order)
    }
    // FINUX-35: no celular o "Hoje" é uma linha recolhida, a análise do mês abre por padrão e as ações vêm logo após o resumo.
    inOrder(view, ['<OverviewQualityBadge', '<OverviewToday', 'ov-dashboard-lead', '<OverviewSummary', '{compact && actions}', '<OverviewBalanceTrend']);
    expect(src('components/overview/OverviewToday.tsx')).not.toMatch(/<details[^>]* open/)
    // FINUX-54: no computador a situação do mês abre a página e o resumo do orçamento é só do celular (no computador, o orçamento aparece uma vez).
    expect(view).toContain('{!compact && verdictOnTop && <OverviewVerdict'); expect(view).toContain('{compact && <OverviewBudgetSummary')
    inOrder(view, ['<OverviewQualityBadge', '<OverviewVerdict', '<OverviewSummary', '<OverviewBalanceTrend', '<OverviewOverdraftOutlook', '<OverviewMovement', '<OverviewBudgetSummary', '{!compact && actions}', 'ov-grid--compact', 'ov-investigate', '<OverviewMonthlyCash', '<OverviewResult', '<OverviewComposition', '<OverviewBalanceCard'])
    // Celular: compromissos e lançamentos antes do orçamento recolhido; desktop: coluna principal e lateral.
    inOrder(view.slice(view.indexOf('ov-grid--compact')), ['{upcoming}', '{recent}', '{budget}', '{evolution}', '{accounts}', '{goals}'])
    inOrder(view.slice(view.indexOf('ov-grid__main')), ['{budget}', '{evolution}', '{recent}', '{accounts}', '{upcoming}', '{goals}', 'ov-investigate'])
    // Os blocos da grade são montados uma vez e só mudam de lugar entre desktop e celular (V4).
    for (const block of ['<OverviewBudgetProgress', '<OverviewEvolutionSection', '<OverviewRecent', '<OverviewAccounts', '<OverviewUpcoming', '<OverviewGoals', '<OverviewAlerts', '<OverviewSummary', '<OverviewMovement', '<OverviewBudgetSummary', '<OverviewSetupGuide', '<OverviewToday', '<OverviewVerdict']) expect(page.split(block)).toHaveLength(2)
    expect(page).not.toContain('OverviewDataQuality')
    for (const legacy of ['Disclosure', 'OverviewDecision', 'OverviewBudgetControl', 'OverviewCashFlow', 'OverviewRecovery', 'OverviewProjectedRecovery', 'OverviewActions', 'OverviewIndicators', 'OverviewAside']) {
      expect(page).not.toContain(legacy)
      expect(existsSync(join(overviewDir, `${legacy}.tsx`))).toBe(false)
    }
  })

  it('os dados que chegam depois não mudam a quebra do cabeçalho: o título tem base fixa, e conta e sino têm largura reservada', () => {
    expect(css).toMatch(/\.ov-header__title \{ flex: 1 1 100%; min-width: 0; \}/)
    expect(css).toMatch(/\.ov-filters select \{ width: 16rem; \}/)
    expect(css).toMatch(/\.ov-bell > button \{ min-width: 3\.75rem; \}/)
    expect(css).toMatch(/@container ov \(min-width: 72rem\) \{\s*\.ov-header \{ flex-wrap: nowrap; \}/)
  })

  it('FINUX-54: nas contas o saldo fica abaixo do nome, que não quebra no meio da palavra, e os valores usam a fonte do texto', () => {
    expect(css).toMatch(/\.ov-accounts \.ov-rows > li > :is\(\.ov-rows__value, \.ov-meta\) \{ grid-column: 2 \/ -1;/)
    expect(css).toMatch(/\.ov-accounts \.ov-rows__main strong \{ overflow-wrap: break-word; \}/)
    expect(css).toContain('--ov-mono: var(--font-ui)'); expect(css).not.toContain('--font-number')
  })

  it('a recuperação do cheque especial é compacta, dentro do bloco do saldo, com medidor acessível', () => {
    const hero = src('components/overview/OverviewBalanceCard.tsx')
    expect(existsSync(join(overviewDir, 'OverviewHero.tsx'))).toBe(false)
    expect(hero).toContain('role="meter"'); expect(hero).toContain('aria-valuetext')
    expect(hero).toMatch(/if \(!overdraft\.eligible\) return null/)
    expect(css).toMatch(/\.ov-meter > span\s*\{[^}]*calc\(100% \* var\(--ov-part\) \/ var\(--ov-whole\)\)/)
  })
})

describe('Estados de carregamento (T14.3)', () => {
  it('esqueletos são neutros e respeitam prefers-reduced-motion; "Carregando" nunca usa a cor de erro', () => {
    expect(css).toMatch(/\.ov-skeleton\s*\{[^}]*var\(--ov-muted-bg\)/)
    expect(css).not.toMatch(/\.ov-skeleton\s*\{[^}]*danger/)
    expect(css).toMatch(/@media \(prefers-reduced-motion: reduce\)\s*\{\s*\.ov-skeleton\s*\{\s*animation:\s*none/)
    for (const file of ['OverviewResult.tsx', 'OverviewBalanceCard.tsx']) expect(src(`components/overview/${file}`)).not.toMatch(/Carregando…'/)
  })
})

describe('Contrato financeiro da Visão Geral', () => {
  it('não calcula dinheiro no navegador: sem soma, arredondamento ou ponto flutuante nos componentes (exceto a geometria do gráfico)', () => {
    expect(overviewFiles.length).toBeGreaterThan(5)
    for (const file of overviewFiles) {
      const source = readFileSync(join(overviewDir, file), 'utf8')
      expect(source, file).not.toMatch(/toFixed|Math\.(round|floor|ceil)|\.reduce\(\s*\([^)]*\)\s*=>\s*[a-z]+\s*\+/)
      // parseFloat só posiciona os pontos e a linha do zero dos gráficos (nunca é exibido nem somado).
      if (!['OverviewEvolution.tsx', 'balanceTrend.ts'].includes(file)) expect(source, file).not.toMatch(/parseFloat/)
    }
    expect(src('api/overview.ts')).not.toMatch(/parseFloat|toFixed|Number\(/)
  })

  it('a navegação não oferece destinos retirados na R00 nem páginas vazias', () => {
    const shell = src('components/AppShell.tsx')
    for (const retired of ['Documentos', 'Inbox', 'Importa', 'Concilia', 'Confer', 'Relatórios']) expect(shell).not.toContain(retired)
    for (const kept of ['Visão Geral', 'Lançamentos', 'Contas', 'Cartões', 'Orçamento', 'Agenda', 'Objetivos']) expect(shell).toContain(`'${kept}'`)
  })
})
