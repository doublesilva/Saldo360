// @vitest-environment node
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { expect, it } from 'vitest'

const read = (file: string) => readFileSync(join(process.cwd(), file), 'utf8')

// FINUX-38: o index.html adianta os dois pedidos da abertura. O navegador só reaproveita a resposta se a URL e o modo forem os mesmos do fetch da tela;
// se um lado mudar sozinho, cada abertura passa a fazer o pedido duas vezes sem nenhum erro visível.
it('os pedidos adiantados pelo index.html são os mesmos que a tela faz', () => {
  const preloads = read('index.html').match(/<link rel="preload"[^>]*>/g) ?? []
  expect(preloads.map(link => /href="([^"]*)"/.exec(link)?.[1])).toEqual(['/api/me', '/api/me/financial-workspace'])
  for (const link of preloads) expect(link).toContain('as="fetch" crossorigin="anonymous"')

  expect(read('src/api/auth.ts')).toContain("fetch('/api/me', {")
  expect(read('src/api/workspaces.ts')).toContain("PERSONAL_URL = '/api/me/financial-workspace'")
})
