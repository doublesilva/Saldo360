import { useCallback, useEffect, useRef, useState } from 'react'
import { Tag, type TagTone } from './ui/Tag'
import { describeSyncError, getSyncMonitor, intervalSourceLabels, syncStatusLabels, triggerLabels, type SyncConnection, type SyncMonitor } from '../api/pluggySyncStatus'
import { syncConnection } from '../api/pluggyPoc'
import { toUserMessage } from '../api/apiErrors'
import { syncHealthLabel, syncHealthNextStep, syncHealthQueryFailed, syncHealthReason, delayedImpact } from '../api/syncHealth'
import { formatDate } from '../money'
import { OperationalError, OperationalLoading } from './OperationalFeedback'
import '../CardProjection.css'

/** Só atenção (falta algo) e problema (falhou) ganham cor; concluída e em andamento ficam neutras. */
const syncTones: Partial<Record<string, TagTone>> = { Failed: 'danger', ConsentExpired: 'danger', CompletedWithErrors: 'warning', SourceNotUpdated: 'warning', NeverSynced: 'warning' }

const dateTime = (iso: string | null) => iso ? `${formatDate(iso.slice(0, 10))} ${new Date(iso).toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit', timeZone: 'America/Sao_Paulo' })}` : '—'
const duration = (seconds: number | null) => seconds === null ? '—' : seconds < 60 ? `${seconds} s` : `${Math.floor(seconds / 60)} min ${seconds % 60} s`

type Load = { key: string; state: 'loading' } | { key: string; state: 'error'; error: unknown } | { key: string; state: 'loaded'; data: SyncMonitor }

/**
 * Sincronização das contas e cartões integrados: última tentativa e sucesso, próxima execução automática, o que mudou, erro resumido, autorização perto do
 * vencimento e as últimas execuções. "Sincronizar agora" usa a mesma sincronização de sempre (a automática nunca roda ao mesmo tempo na mesma conexão).
 */
export function PluggySyncPanel({ workspaceId, refreshKey = '', onChanged, highlight }: { highlight?: string[]; workspaceId: string; refreshKey?: string; onChanged?: () => void }) {
  const [reload, setReload] = useState(0)
  // O erro do botão sobrevive ao recarregamento da lista (que desmonta os cartões): fica por conexão.
  const [errors, setErrors] = useState<Record<string, string | null>>({})
  const key = `${workspaceId}|${refreshKey}|${reload}`
  const [loaded, setLoaded] = useState<Load>({ key, state: 'loading' })
  const visible: Load = loaded.key === key ? loaded : { key, state: 'loading' }
  useEffect(() => {
    const controller = new AbortController()
    getSyncMonitor(workspaceId, controller.signal)
      .then(data => { if (!controller.signal.aborted) setLoaded({ key, state: 'loaded', data }) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setLoaded({ key, state: 'error', error }) })
    return () => controller.abort()
  }, [workspaceId, key])

  const refresh = useCallback(() => { setReload(value => value + 1); onChanged?.() }, [onChanged])
  if (visible.state === 'loaded' && (visible.data.connections ?? []).length === 0) return null
  return <section className="pluggy-sync" aria-labelledby="pluggy-sync-title">
    <h4 id="pluggy-sync-title">Sincronização</h4>
    {visible.state === 'loading' && <OperationalLoading>Carregando a sincronização…</OperationalLoading>}
    {visible.state === 'error' && <>
      <p className="pluggy-sync__query-failed"><strong>{syncHealthQueryFailed}</strong> O estado das conexões é desconhecido até a consulta funcionar.</p>
      <OperationalError error={visible.error} onRetry={() => setReload(value => value + 1)} />
    </>}
    {visible.state === 'loaded' && <>
      <AutoSummary auto={visible.data.auto} />
      <ul className="card-installments__list">{visible.data.connections.map(connection => <Connection key={connection.connectionId} workspaceId={workspaceId} connection={connection} autoEnabled={visible.data.auto.enabled} highlighted={highlight?.includes(connection.connectionId) ?? false} focusTitle={highlight?.[0] === connection.connectionId} error={errors[connection.connectionId] ?? null}
        onError={message => setErrors(current => ({ ...current, [connection.connectionId]: message }))} onDone={refresh} />)}</ul>
    </>}
  </section>
}

function AutoSummary({ auto }: { auto: SyncMonitor['auto'] }) {
  if (!auto.enabled) return <p className="meta">Sincronização automática desligada: use "Sincronizar agora".</p>
  const hours = auto.effectiveIntervalHours ?? auto.intervalHours
  const source = auto.intervalSource ? ` (${intervalSourceLabels[auto.intervalSource]})` : ''
  const window = auto.windowStartHour === 0 && auto.windowEndHour === 24 ? '' : `, entre ${auto.windowStartHour}h e ${auto.windowEndHour}h`
  return <p className="meta">Sincronização automática · a cada {hours} h{source}{window}. Só consulta o banco de novo quando a instituição tem dados novos; depois de uma falha, tenta antes, com espera crescente.</p>
}

function Connection({ workspaceId, connection, autoEnabled, highlighted, focusTitle, error, onError, onDone }: { workspaceId: string; connection: SyncConnection; autoEnabled: boolean; highlighted: boolean; focusTitle: boolean; error: string | null; onError: (message: string | null) => void; onDone: () => void }) {
  const [busy, setBusy] = useState(false)
  const title = useRef<HTMLHeadingElement>(null)
  // Vindo da Visão Geral: leva o foco ao título da conexão destacada (sem iniciar nenhuma sincronização).
  useEffect(() => { if (focusTitle) { title.current?.focus(); title.current?.scrollIntoView?.({ block: 'center' }) } }, [focusTitle])
  const run = async () => {
    setBusy(true); onError(null)
    try { await syncConnection(workspaceId, connection.connectionId) } catch (failure: unknown) { onError(toUserMessage(failure)) } finally { setBusy(false); onDone() }
  }
  const problem = connection.status === 'Failed' || connection.status === 'CompletedWithErrors' || connection.status === 'ConsentExpired'
  const reason = describeSyncError(connection.lastError)
  return <li className={`card-installments__chain${highlighted ? ' pluggy-sync__item--highlight' : ''}`} aria-current={highlighted || undefined} aria-label={`Sincronização de ${connection.label ?? connection.institution ?? 'conexão'}`}>
    <div>
      <h5 ref={title} tabIndex={-1} className="pluggy-sync__title">{connection.label ?? connection.institution ?? 'Conexão'}</h5>{' '}
      <Tag tone={syncTones[connection.status]}>{syncStatusLabels[connection.status]}</Tag>{' '}
      <span className="meta">{connection.integratedAccounts} conta(s)/cartão(ões) integrado(s)</span>
    </div>
    {connection.health && <div className="pluggy-sync__health" data-state={connection.health.state}>
      <p><strong>{syncHealthLabel[connection.health.state]}</strong>{syncHealthReason(connection.health, dateTime) && ` · ${syncHealthReason(connection.health, dateTime)}`}</p>
      {connection.health.state === 'Delayed' && <p className="meta">{delayedImpact}</p>}
      <p className="meta">Última importação bem-sucedida: {connection.health.lastSuccessAt ? dateTime(connection.health.lastSuccessAt) : 'nenhuma ainda'}{syncHealthNextStep(connection.health, autoEnabled) ? ` · Próximo passo: ${syncHealthNextStep(connection.health, autoEnabled)}` : ''}</p>
    </div>}
    <dl className="card-overview__facts">
      <div><dt>Última atualização informada pelo banco</dt><dd>{dateTime(connection.sourceUpdatedAt)}</dd></div>
      <div><dt>Última tentativa</dt><dd>{dateTime(connection.lastAttemptAt)}{connection.lastTrigger ? ` · ${triggerLabels[connection.lastTrigger]}` : ''}</dd></div>
      <div><dt>Última sincronização bem-sucedida</dt><dd>{dateTime(connection.lastSuccessAt)}</dd></div>
      <div><dt>Próxima sincronização</dt><dd>{autoEnabled ? dateTime(connection.nextAttemptAt) : 'Automática desligada'}</dd></div>
      <div><dt>Última execução</dt><dd>{duration(connection.lastDurationSeconds)} · {connection.lastCreated} novo(s), {connection.lastUpdated} atualizado(s)</dd></div>
    </dl>
    {connection.status === 'ConsentExpired' && !connection.health && <p className="notice notice--warning" role="alert">A autorização desta conexão expirou: renove-a no Meu Pluggy. Enquanto isso nada é atualizado.</p>}
    {connection.status === 'SourceNotUpdated' && <p className="meta">A instituição ainda não trouxe dados novos desde a última sincronização{autoEnabled ? '; o Saldo360 verifica de novo sozinho.' : '. A sincronização automática está desligada: use "Sincronizar agora" quando quiser verificar.'}</p>}
    {connection.consentExpiringSoon && connection.consentExpiresAt && <p className="notice notice--warning" role="status">A autorização vence em {formatDate(connection.consentExpiresAt.slice(0, 10))}. Renove-a no Meu Pluggy para não interromper a atualização.</p>}
    {problem && reason && connection.status !== 'ConsentExpired' && <p className="meta" role="status">{reason}{connection.consecutiveFailures > 1 ? ` (${connection.consecutiveFailures} falhas seguidas)` : ''}</p>}
    {error && <p className="field-error" role="alert">{error}</p>}
    <button type="button" className="button--primary" disabled={busy || connection.status === 'Running'} onClick={() => void run()}>{busy ? 'Sincronizando…' : 'Sincronizar agora'}</button>
    {connection.recentRuns.length > 0 && <details><summary>Últimas execuções ({connection.recentRuns.length})</summary>
      <table className="card-installments__table">
        <thead><tr><th scope="col">Início</th><th scope="col">Origem</th><th scope="col">Resultado</th><th scope="col">Novos / atualizados</th></tr></thead>
        <tbody>{connection.recentRuns.map(item => <tr key={item.id}>
          <td>{dateTime(item.startedAt)}</td><td>{triggerLabels[item.trigger] ?? item.trigger}</td>
          <td>{syncStatusLabels[item.status]}{describeSyncError(item.errorSummary) ? ` — ${describeSyncError(item.errorSummary)}` : ''}</td>
          <td>{item.created} / {item.updated}</td>
        </tr>)}</tbody>
      </table>
    </details>}
  </li>
}
