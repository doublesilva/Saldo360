import { describe, expect, it } from 'vitest'
import type { BankSource } from '../../api/overview'
import { syncedLabel } from './qualityPoints'
import { dateTime } from './overviewText'

const src = (accounts: number, integrated: number, synced: number, oldestSyncAt: string | null): BankSource => ({ accounts, integrated, synced, oldestSyncAt })

describe('FINUX-36: horário do selo pelo recorte exibido', () => {
  it('uma conta: o horário dela, não o da conexão sincronizada por último', () => {
    expect(syncedLabel(src(1, 1, 1, '2026-12-17T13:33:00Z'), '2026-12-17T16:01:00Z', true)).toBe('Banco sincronizado 17/12/2026 às 10:33')
  })
  it('várias contas: diz que é a mais antiga', () => {
    expect(syncedLabel(src(2, 2, 2, '2026-12-17T13:33:00Z'), '2026-12-17T16:01:00Z', true)).toBe('Sincronização mais antiga 17/12/2026 às 10:33')
  })
  it('conta integrada nunca sincronizada não deixa o selo afirmar um horário', () => {
    expect(syncedLabel(src(2, 2, 1, '2026-12-17T13:33:00Z'), '2026-12-17T16:01:00Z', true)).toBe('1 de 2 contas sincronizadas')
    expect(syncedLabel(src(1, 1, 0, null), '2026-12-17T16:01:00Z', true)).toBe('Sem sincronização com o banco')
  })
  it('recorte só com contas manuais não herda a sincronização de outras contas', () => {
    expect(syncedLabel(src(1, 0, 0, null), '2026-12-17T16:01:00Z', true)).toBe('Sem integração bancária')
  })
  it('sem a origem do recorte, usa a última sincronização das conexões', () => {
    expect(syncedLabel(null, '2026-12-17T16:01:00Z', true)).toBe('Banco sincronizado 17/12/2026 às 13:01')
    expect(syncedLabel(src(0, 0, 0, null), null, true)).toBe('Sem sincronização com o banco')
    expect(syncedLabel(undefined, null, false)).toBe('Sem integração bancária')
  })
  it('no celular o texto é curto, e com várias contas diz até quando todas estão sincronizadas', () => {
    expect(syncedLabel(src(1, 1, 1, '2026-12-17T13:33:00Z'), null, true, true)).toBe('Sincronizado 17/12 às 10:33')
    expect(syncedLabel(src(2, 2, 2, '2026-12-17T13:33:00Z'), '2026-12-17T16:01:00Z', true, true)).toBe('Sincronizado até 17/12 às 10:33')
    expect(syncedLabel(null, '2026-12-17T16:01:00Z', true, true)).toBe('Sincronizado 17/12 às 13:01')
    expect(syncedLabel(src(2, 2, 1, '2026-12-17T13:33:00Z'), null, true, true)).toBe('1 de 2 contas sincronizadas')
  })
})

describe('dateTime no fuso de Brasília', () => {
  it('entre 21h e 23h59 a data continua a do dia em Brasília', () => {
    expect(dateTime('2026-12-18T01:30:00Z')).toBe('17/12/2026 às 22:30')
    expect(dateTime('2026-12-17T03:00:00Z')).toBe('17/12/2026 às 00:00')
  })
  it('valor ausente ou inválido não vira data', () => {
    expect(dateTime(null)).toBeNull(); expect(dateTime('não é data')).toBeNull()
  })
})
