// @vitest-environment node
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { describe, expect, it } from 'vitest'

// FINUX-29 — os tokens semânticos têm de manter contraste WCAG 2.2 AA em cada tema em uso (claro, escuro do sistema e shell autenticado escuro).
const read = (file: string) => readFileSync(join(process.cwd(), 'src', file), 'utf8')
const indexCss = read('index.css')
const shellCss = read('AppShell.css')

function declarations(block: string) {
  const tokens: Record<string, string> = {}
  for (const [, name, value] of block.matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g)) tokens[name] = value.trim()
  return tokens
}
const rootBlock = indexCss.match(/:root\s*\{([\s\S]*?)\n\}/)![1]
const darkBlock = indexCss.match(/prefers-color-scheme: dark\)\s*\{\s*:root\s*\{([\s\S]*?)\n\s*\}\s*\}/)![1]
const shellBlock = shellCss.match(/\.page--authenticated, \.app-shell \{([\s\S]*?)\n\}/)![1]

const light = declarations(rootBlock)
const themes = {
  claro: light,
  'escuro do sistema': { ...light, ...declarations(darkBlock) },
  'shell autenticado': { ...light, ...declarations(shellBlock) },
} as Record<string, Record<string, string>>

function resolve(tokens: Record<string, string>, name: string): string {
  const value = tokens[name]
  const ref = value?.match(/^var\((--[\w-]+)\)$/)
  return ref ? resolve(tokens, ref[1]) : value
}
function channel(hex: string, index: number) {
  const c = parseInt(hex.slice(1 + index * 2, 3 + index * 2), 16) / 255
  return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
}
function luminance(hex: string) { return 0.2126 * channel(hex, 0) + 0.7152 * channel(hex, 1) + 0.0722 * channel(hex, 2) }
export function contrast(a: string, b: string) {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x)
  return (hi + 0.05) / (lo + 0.05)
}

const textOnSurface = ['--text', '--muted', '--ok', '--fail', '--warning', '--accent', '--series-1', '--series-2', '--series-3', '--series-4', '--series-5', '--series-6', '--series-7', '--series-other']
const surfaces = ['--bg', '--surface', '--surface-muted']

describe('Tokens semânticos (FINUX-29)', () => {
  for (const [theme, tokens] of Object.entries(themes)) {
    describe(theme, () => {
      it('texto, estados e ação têm contraste de texto (4,5:1) sobre as superfícies', () => {
        for (const surface of surfaces) for (const name of textOnSurface.slice(0, 6)) {
          expect(contrast(resolve(tokens, name), resolve(tokens, surface)), `${name} sobre ${surface}`).toBeGreaterThanOrEqual(4.5)
        }
      })
      it('texto sobre o fundo de ação tem 4,5:1 e o foco tem 3:1 contra o fundo', () => {
        expect(contrast(resolve(tokens, '--on-accent'), resolve(tokens, '--accent'))).toBeGreaterThanOrEqual(4.5)
        for (const surface of surfaces) expect(contrast(resolve(tokens, '--focus'), resolve(tokens, surface)), `foco sobre ${surface}`).toBeGreaterThanOrEqual(3)
      })
      it('o contorno de campo e botão tem 3:1 sobre as superfícies (WCAG 1.4.11)', () => {
        for (const surface of surfaces) expect(contrast(resolve(tokens, '--border-control'), resolve(tokens, surface)), `--border-control sobre ${surface}`).toBeGreaterThanOrEqual(3)
      })
      it('as séries dos gráficos são distinguíveis do fundo (3:1, elemento gráfico)', () => {
        for (const name of textOnSurface.slice(6)) expect(contrast(resolve(tokens, name), resolve(tokens, '--surface')), name).toBeGreaterThanOrEqual(3)
      })
    })
  }

  it('o menu do aplicativo usa tokens com contraste de texto (4,5:1)', () => {
    const shell = themes['shell autenticado']
    for (const [text, background] of [['--nav-text', '--nav-bg'], ['--nav-hover-text', '--nav-hover'], ['--nav-active-text', '--nav-active'], ['--muted', '--nav-bg'], ['--accent', '--nav-group-active']]) {
      expect(contrast(resolve(shell, text), resolve(shell, background)), `${text} sobre ${background}`).toBeGreaterThanOrEqual(4.5)
    }
  })

  it('define os tokens de altura de controle, sombra, camada e título (FINUX-51)', () => {
    for (const token of ['--text-xl', '--control-height', '--control-height-compact', '--shadow-overlay', '--scrim', '--z-sticky', '--z-nav', '--z-popover', '--z-dialog']) expect(light[token], token).toBeTruthy()
  })

  it('define escalas de espaçamento, raios e tipografia e números tabulares', () => {
    for (const token of ['--space-1', '--space-6', '--radius-control', '--radius-panel', '--radius-pill', '--text-xs', '--text-metric', '--font-number', '--action', '--state-danger']) expect(light[token], token).toBeTruthy()
    expect(indexCss).toMatch(/\.financial-amount\s*\{[^}]*tabular-nums/)
  })
})
