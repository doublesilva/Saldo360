// @vitest-environment node
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { describe, expect, it } from 'vitest'

const root = join(process.cwd(), 'src')
const find = (base: string) => ['', '.tsx', '.ts'].map(ending => base + ending).find(file => existsSync(file) && statSync(file).isFile())
/** Arquivos que a abertura traz: segue só as importações estáticas com código (as de tipo somem e as dinâmicas viram outro arquivo), na ordem em que entram no pacote. */
const reach = (file: string, seen: string[] = []): string[] => {
  if (seen.includes(file)) return seen
  seen.push(file)
  if (!file.endsWith('.css')) for (const [, path] of readFileSync(file, 'utf8').matchAll(/^import\s+(?!type\b)(?:[^'"]*?from\s+)?'(\.[^']+)'/gm)) {
    const target = find(resolve(dirname(file), path))
    if (target) reach(target, seen)
  }
  return seen
}
const opening = reach(join(root, 'main.tsx'))

describe('FINUX-38: cada tela em seu arquivo', () => {
  it('a abertura não importa diretamente nenhuma das outras telas', () => {
    const screens = [...readFileSync(join(root, 'components/screens.ts'), 'utf8').matchAll(/import\('\.\/([^']+)'\)/g)].map(([, name]) => join(root, 'components', `${name}.tsx`))
    expect(screens).toHaveLength(14)
    expect(screens.filter(file => !existsSync(file))).toEqual([])
    expect(screens.filter(file => opening.includes(file))).toEqual([])
    expect(opening).toContain(join(root, 'components/overview/Overview.tsx'))
  })

  it('todo CSS do site entra na abertura, na ordem de screenStyles.ts: nenhum depende de qual tela foi aberta', () => {
    const imported = readdirSync(root, { recursive: true, encoding: 'utf8' }).filter(file => /\.tsx?$/.test(file) && !/\.test\.tsx?$/.test(file)).flatMap(file =>
      [...readFileSync(join(root, file), 'utf8').matchAll(/^import '(\.[^']+\.css)'/gm)].map(([, path]) => resolve(dirname(join(root, file)), path)))
    expect([...new Set(imported)].filter(file => !opening.includes(file))).toEqual([])
    const listed = [...readFileSync(join(root, 'screenStyles.ts'), 'utf8').matchAll(/^import '([^']+)'/gm)].map(([, path]) => resolve(root, path))
    expect(opening.filter(file => listed.includes(file))).toEqual(listed)
  })
})
