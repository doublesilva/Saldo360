import { describe, expect, it } from 'vitest'
import { syncHealthNextStep, syncHealthReason, type SyncHealth } from './syncHealth'

const stale: SyncHealth = { state: 'NeedsAttention', reason: 'SourceStale', lastSuccessAt: '2026-12-11T07:03:39Z', overdueSince: null, sourceUpdatedAt: '2026-10-27T22:23:56Z' }
const day = (iso: string) => iso.slice(0, 10)

describe('saúde da sincronização — banco sem dados novos', () => {
  it('o motivo diz desde quando o banco não envia dados', () => expect(syncHealthReason(stale, day)).toBe('O banco não envia dados novos desde 2026-10-27.'))
  it('sem a data, não inventa uma', () => expect(syncHealthReason({ ...stale, sourceUpdatedAt: null }, day)).toBe('O banco não envia dados novos há dias.'))
  it('o próximo passo é no Meu Pluggy, não "Sincronizar agora"', () =>
    expect(syncHealthNextStep(stale, true)).toBe('Atualize a conexão no Meu Pluggy; se a conta foi encerrada, desative-a no Saldo360.'))
  it('falha comum continua pedindo nova tentativa', () =>
    expect(syncHealthNextStep({ ...stale, reason: 'RunFailed', sourceUpdatedAt: null }, true)).toBe('Use "Sincronizar agora" para tentar de novo.'))
})
