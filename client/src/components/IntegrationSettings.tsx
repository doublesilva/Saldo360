import { useEffect, useRef, useState, type FormEvent } from 'react'
import { ApiRequestError, toUserMessage } from '../api/apiErrors'
import { listIntegrations, removeIntegration, saveIntegration, testIntegration, type Integration, type IntegrationList, type IntegrationState } from '../api/integrations'
import { FieldError, OperationalError, OperationalLoading, OperationalUnavailable } from './OperationalFeedback'
import { SettingsLink } from './SettingsLink'
import { FormTitle } from './ui/FormTitle'
import { Tag, type TagTone } from './ui/Tag'

const dateTime = new Intl.DateTimeFormat('pt-BR', { timeZone: 'America/Sao_Paulo', day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })
const when = (value: string) => dateTime.format(new Date(value)).replace(', ', ' às ')
const states: Record<IntegrationState, [string, TagTone]> = { NotConfigured: ['Não configurada', 'neutral'], Configured: ['Configurada', 'neutral'], Unreadable: ['Informe de novo', 'warning'] }
/** O servidor já diz o que houve e o que fazer: o complemento padrão de conflito só confundiria. */
const messageOf = (cause: unknown) => cause instanceof ApiRequestError && cause.code?.startsWith('INTEGRATION_') ? cause.message : toUserMessage(cause)

/**
 * Integrações (FINUX-23): só para quem administra a instalação. A credencial é digitada aqui, conferida no terceiro e guardada cifrada; a tela nunca a recebe de volta.
 * Os campos vêm do servidor: outra integração não exige mudar esta tela.
 */
export function IntegrationSettings() {
  const [list, setList] = useState<IntegrationList | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [reload, setReload] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    listIntegrations(controller.signal).then(value => { if (!controller.signal.aborted) { setList(value); setError(null) } })
      .catch((cause: unknown) => { if (!controller.signal.aborted) setError(cause) })
    return () => controller.abort()
  }, [reload])
  const refresh = () => setReload(value => value + 1)
  const replace = (item: Integration) => setList(current => current && { ...current, items: current.items.map(other => other.key === item.key ? item : other) })

  return <div className="settings-panel">
    <h2 className="sr-only">Integrações</h2>
    <p className="meta">A credencial vale para todos os usuários e fica cifrada no servidor. Cada pessoa ainda escolhe se quer usar. <SettingsLink tab="family">Abrir Família e avisos</SettingsLink></p>
    {!list && error === null && <OperationalLoading>Carregando as integrações…</OperationalLoading>}
    {error !== null && <OperationalError error={error} onRetry={() => { setError(null); refresh() }} />}
    {list && !list.vaultReady && <OperationalUnavailable>Falta a chave de proteção no servidor. Crie-a, como explica o guia de publicação, e atualize esta página para informar uma credencial.</OperationalUnavailable>}
    {list?.items.map(item => <IntegrationCard key={item.key} item={item} vaultReady={list.vaultReady} onChange={replace} onStale={refresh} />)}
  </div>
}

function IntegrationCard({ item, vaultReady, onChange, onStale }: { item: Integration; vaultReady: boolean; onChange: (item: Integration) => void; onStale: () => void }) {
  const [mode, setMode] = useState<'view' | 'edit' | 'remove'>('view')
  const [busy, setBusy] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const title = useRef<HTMLHeadingElement>(null)
  const id = `integration-${item.key}`
  const stored = item.state !== 'NotConfigured'
  const [stateText, tone] = states[item.state]

  const open = (next: 'edit' | 'remove') => { setMode(next); setMessage(null); setError(null) }
  // O botão que tinha o foco deixa de existir: o foco volta ao título da integração.
  const close = () => { setMode('view'); setError(null); title.current?.focus() }
  const run = async (label: string, action: () => Promise<Integration>, done: (next: Integration) => string, closes = false) => {
    if (busy) return
    setBusy(label); setMessage(null); setError(null)
    try {
      const next = await action()
      onChange(next)
      if (closes) close()
      setMessage(done(next))
    } catch (cause: unknown) {
      if (cause instanceof ApiRequestError && cause.kind === 'validation') throw cause
      setError(messageOf(cause)); onStale()
    } finally { setBusy(null) }
  }

  return <section className="card" aria-labelledby={id} aria-busy={busy !== null}>
    <div className="settings-integration__head"><h3 id={id} ref={title} tabIndex={-1}>{item.name}</h3><Tag tone={tone}>{stateText}</Tag></div>
    <p>{item.description}</p>
    {item.state === 'Configured' && <p className="settings-integration__account"><strong>{item.accountLabel}</strong>{item.updatedAt && <span className="meta">Credencial salva em {when(item.updatedAt)}</span>}</p>}
    {item.state === 'Unreadable' && vaultReady && <p role="note">A chave de proteção do servidor mudou, e a credencial guardada{item.accountLabel ? ` de ${item.accountLabel}` : ''} não pode mais ser aberta. Informe-a de novo.</p>}

    {mode === 'edit' && <CredentialForm item={item} busy={busy !== null} onCancel={close}
      onSubmit={values => run('save', () => saveIntegration(item.key, values), next => `Credencial conferida e salva. Conta em uso: ${next.accountLabel}.`, true)} />}
    {mode === 'remove' && <div role="group" aria-labelledby={`${id}-remove`}>
      <FormTitle as="h4" id={`${id}-remove`}>Remover a credencial?</FormTitle>
      <p>{item.name} para de funcionar para todos na hora. Para voltar, será preciso informar a credencial de novo.</p>
      <div className="form__actions settings-integration__actions">
        <button type="button" className="button--danger" disabled={busy !== null} onClick={() => void run('remove', () => removeIntegration(item.key), () => 'Credencial removida.', true)}>{busy === 'remove' ? 'Removendo…' : 'Remover credencial'}</button>
        <button type="button" disabled={busy !== null} onClick={close}>Cancelar</button>
      </div>
    </div>}
    {mode === 'view' && (stored || vaultReady) && <div className="form__actions settings-integration__actions">
      {vaultReady && <button type="button" className={stored ? undefined : 'button--primary'} disabled={busy !== null} onClick={() => open('edit')}>{stored ? 'Trocar credencial' : 'Informar credencial'}</button>}
      {item.state === 'Configured' && <button type="button" disabled={busy !== null}
        onClick={() => void run('test', () => testIntegration(item.key), next => `Funcionando: a credencial de ${next.accountLabel} foi reconhecida agora. Nada foi enviado.`)}>{busy === 'test' ? 'Testando…' : 'Testar'}</button>}
      {stored && <button type="button" disabled={busy !== null} onClick={() => open('remove')}>Remover</button>}
    </div>}
    <p role="status" className="settings-integration__message">{message}</p>
    {error && <p className="field-error" role="alert">{error}</p>}
  </section>
}

function CredentialForm({ item, busy, onSubmit, onCancel }: { item: Integration; busy: boolean; onSubmit: (values: Record<string, string>) => Promise<void>; onCancel: () => void }) {
  const [values, setValues] = useState<Record<string, string>>({})
  const [errors, setErrors] = useState<Record<string, string[]>>({})
  const submit = async (event: FormEvent) => {
    event.preventDefault()
    const missing = Object.fromEntries(item.fields.filter(field => !values[field.key]?.trim()).map(field => [field.key, [`Informe: ${field.label}.`]]))
    setErrors(missing)
    if (Object.keys(missing).length > 0) return
    try { await onSubmit(values) } catch (cause: unknown) { setErrors((cause as ApiRequestError).fieldErrors) }
  }
  const known = new Set(item.fields.map(field => field.key))
  const others = Object.entries(errors).find(([key]) => !known.has(key))?.[1]
  const id = (key: string, part: string) => `integration-${item.key}-${key}-${part}`
  return <form className="form settings-terms__form" noValidate autoComplete="off" aria-label={`Credencial: ${item.name}`} onSubmit={event => void submit(event)}>
    <FormTitle as="h4">{item.state === 'NotConfigured' ? 'Informar credencial' : 'Trocar credencial'}</FormTitle>
    {item.fields.map(field => <div key={field.key} className="settings-integration__field">
      <label htmlFor={id(field.key, 'input')}>{field.label}</label>
      <p className="meta" id={id(field.key, 'help')}>{field.help}</p>
      <input id={id(field.key, 'input')} type={field.secret ? 'password' : 'text'} autoComplete="off" autoCapitalize="none" spellCheck={false} maxLength={500} value={values[field.key] ?? ''}
        onChange={event => setValues(current => ({ ...current, [field.key]: event.target.value }))}
        aria-invalid={Boolean(errors[field.key])} aria-describedby={`${id(field.key, 'help')}${errors[field.key] ? ` ${id(field.key, 'error')}` : ''}`} />
      <FieldError id={id(field.key, 'error')} errors={errors[field.key]} />
    </div>)}
    {item.accountLabel && <p className="meta">Se for de outra conta, quem já usa a integração precisará vincular de novo.</p>}
    <FieldError id={id('form', 'error')} errors={others} />
    <div className="form__actions settings-integration__actions"><button type="submit" className="button--primary" disabled={busy}>{busy ? 'Conferindo…' : 'Conferir e salvar'}</button><button type="button" disabled={busy} onClick={onCancel}>Cancelar</button></div>
  </form>
}
