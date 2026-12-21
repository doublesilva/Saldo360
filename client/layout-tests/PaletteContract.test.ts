// @vitest-environment node
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join, relative } from 'node:path'
import { describe, expect, it } from 'vitest'

// F8 (relatório Folio): uma paleta só. As cores vêm dos tokens de index.css/AppShell.css; nenhuma folha de estilo de tela define cor fixa
// (que some ou perde contraste no tema escuro do shell) nem usa variável que o sistema de tokens não define.
const src = join(process.cwd(), 'src')
const tokenFiles = new Set(['index.css', 'AppShell.css'])
const sheets = (dir: string): string[] => readdirSync(dir).flatMap((name) => {
  const path = join(dir, name)
  return statSync(path).isDirectory() ? sheets(path) : name.endsWith('.css') ? [path] : []
})
const all = sheets(src)
const screens = all.filter((path) => !tokenFiles.has(relative(src, path)))
const css = (path: string) => readFileSync(path, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '')
const withoutTokens = (sheet: string) => sheet.replace(/--[\w-]+\s*:[^;}]+[;}]/g, '')

describe('Paleta única (F8)', () => {
  it('folhas de tela não usam cor hexadecimal fixa', () => {
    const offenders = screens.flatMap((path) => (css(path).match(/#[0-9a-fA-F]{3,8}\b/g) ?? []).map((hex) => `${relative(src, path)}: ${hex}`))
    expect(offenders).toEqual([])
  })

  // FINUX-51: cor fixa só dentro da definição de um token, inclusive nas folhas de tokens (o menu lateral tinha nove) e em rgb() ou por nome.
  it('nenhuma cor fixa fora das definições de tokens', () => {
    const offenders = all.flatMap((path) => (withoutTokens(css(path)).match(/#[0-9a-fA-F]{3,8}\b|rgba?\([^)]*\)|hsla?\([^)]*\)|(?<![\w-])(?:white|black)(?![\w-])/g) ?? [])
      .map((color) => `${relative(src, path)}: ${color}`))
    expect(offenders).toEqual([])
  })

  // U14: o contorno de divisor (--border) tem 1,3–1,6:1; campo e botão precisam de 3:1 (WCAG 1.4.11), que só o --border-control garante.
  it('campos e botões não usam o contorno de divisor', () => {
    const control = /input|select|textarea|button/ // elemento ou classe (.ov-bell__button, .ov-icon-button)
    const weak = /border(?:-color)?\s*:[^;]*var\(--(?:border|en-border|ov-border)\)/
    const cells = new Set(['button.calendar-day, .calendar-day--empty']) // célula do calendário: o contorno é a grade, não o limite de um controle
    const offenders = all.flatMap((path) => [...css(path).matchAll(/([^{}]+)\{([^{}]*)\}/g)]
      .map(([, selector, body]) => [selector.trim().replace(/\s+/g, ' '), body] as const)
      .filter(([selector, body]) => control.test(selector) && weak.test(body) && !cells.has(selector)).map(([selector]) => `${relative(src, path)}: ${selector}`))
    expect(offenders).toEqual([])
  })

  it('nenhum texto abaixo de 12 px: tamanho fixo menor que --text-xs não existe, e o <small> tem piso', () => {
    const tooSmall = (value: string) => {
      const match = value.trim().match(/^(\d*\.?\d+)(rem|em|px)$/)
      if (!match) return false
      const size = Number.parseFloat(match[1])
      return match[2] === 'px' ? size < 12 : size < 0.75
    }
    const offenders = all.flatMap((path) => [...css(path).matchAll(/font-size\s*:\s*([^;}]+)/g)].filter((match) => tooSmall(match[1])).map((match) => `${relative(src, path)}: ${match[1].trim()}`))
    expect(offenders).toEqual([])
    expect(css(join(src, 'index.css'))).toMatch(/small \{ font-size: max\(var\(--text-xs\), \.83em\); \}/)
  })

  // Telas migradas: componentes-base (FINUX-50). Tamanho, raio, espaço, camada, sombra e altura de controle vêm só dos tokens.
  it('nas folhas migradas, tamanho, raio, espaço, camada e sombra só por token', () => {
    const migrated = [join(src, 'components', 'ui', 'ui.css')]
    const allowed = new Set(['0', 'none', 'inherit', '50%'])
    const offenders = migrated.flatMap((path) => [...css(path).matchAll(/(?<![\w-])(font-size|border-radius|gap|row-gap|column-gap|z-index|box-shadow|min-height)\s*:\s*([^;}]+)/g)]
      .filter(([, , value]) => !value.includes('var(--') && !allowed.has(value.trim())).map(([, property, value]) => `${relative(src, path)}: ${property}: ${value.trim()}`))
    expect(offenders).toEqual([])
    const weights = migrated.flatMap((path) => [...css(path).matchAll(/font-weight\s*:\s*([^;}]+)/g)].map((match) => match[1].trim()).filter((value) => value !== '400' && value !== '600'))
    expect(weights).toEqual([])
  })

  it('toda variável usada sem valor de reserva é definida em alguma folha', () => {
    const defined = new Set(all.flatMap((path) => [...css(path).matchAll(/(--[\w-]+)\s*:/g)].map((match) => match[1])))
    const inlineOnly = new Set(['--ov-part', '--ov-whole', '--bar-part', '--bar-whole', '--sk-h', '--sk-w']) // definidas por style no componente
    const missing = screens.flatMap((path) => [...css(path).matchAll(/var\((--[\w-]+)\s*\)/g)]
      .map((match) => match[1]).filter((name) => !defined.has(name) && !inlineOnly.has(name)).map((name) => `${relative(src, path)}: ${name}`))
    expect([...new Set(missing)]).toEqual([])
  })

  it('passar do limite do orçamento é atenção (âmbar), não alerta vermelho', () => {
    const overview = css(join(src, 'Overview.css'))
    expect(overview).toMatch(/\.ov \.budget-bar__over \{ background: var\(--ov-warning\)/)
    expect(css(join(src, 'components', 'ui', 'ui.css'))).toMatch(/\.budget-bar__over \{ background: var\(--warning\)/)
  })
})
