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

describe('Paleta única (F8)', () => {
  it('folhas de tela não usam cor hexadecimal fixa', () => {
    const offenders = screens.flatMap((path) => (css(path).match(/#[0-9a-fA-F]{3,8}\b/g) ?? []).map((hex) => `${relative(src, path)}: ${hex}`))
    expect(offenders).toEqual([])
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
