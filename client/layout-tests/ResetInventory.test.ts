// @vitest-environment node
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { expect, it } from 'vitest'
import { resetGroups, resetLosses } from '../src/components/resetGroups.ts'

/** Tabelas que não são de um orçamento: o reset não as toca. */
const outside = ['FinancialWorkspaces', 'ServiceAccounts', 'ServiceAccountIdentifiers', 'UserSessions', 'DataProtectionKeys', 'Users', 'Families', 'FamilyMembers', 'FamilyInvitations', 'IntegrationCredentials']

// O servidor apaga toda tabela com WorkspaceId e devolve a contagem pelo nome dela. Sem um nome legível, a tela não diria o que será perdido (FINUX-60).
it('toda tabela que o reset apaga tem um nome legível, em um só assunto', () => {
  const context = readFileSync(resolve(process.cwd(), '../src/Saldo360.Infrastructure/Persistence/Saldo360DbContext.cs'), 'utf8')
  const tables = [...context.matchAll(/public DbSet<[\w.]+> (\w+)/g)].map(([, name]) => name).filter(name => !outside.includes(name))
    .map(name => name.replace(/^Financial/, '')).map(name => name[0].toLowerCase() + name.slice(1))
  const named = resetGroups.flatMap(group => Object.keys(group.items))
  expect(tables.length).toBeGreaterThan(50)
  expect([...named].sort()).toEqual([...tables].sort())
})

it('mostra só o que existe, soma por assunto e não esconde uma tabela sem nome', () => {
  expect(resetLosses({ accounts: 2, transactions: 4, goals: 0, tabelaNova: 3 })).toEqual([
    { title: 'Contas e lançamentos', total: 6, items: [{ label: 'Contas', count: 2 }, { label: 'Lançamentos', count: 4 }] },
    { title: 'Outros registros', total: 3, items: [{ label: 'Registros internos', count: 3 }] },
  ])
})
