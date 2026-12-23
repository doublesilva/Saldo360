import { useEffect, useRef, useState } from 'react'
import { resetLosses } from './resetGroups'
import { previewFinancialReset, resetFinancialWorkspace, type ResetPreview, type ResetResult } from '../api/financialReset'

const count = new Intl.NumberFormat('pt-BR')

export function FinancialReset({ workspaceId, onReset }: { workspaceId: string; onReset: (result: ResetResult) => void }) {
  const [open, setOpen] = useState(false)
  const [preview, setPreview] = useState<ResetPreview | null>(null)
  const [confirmation, setConfirmation] = useState('')
  const [loading, setLoading] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [revision, setRevision] = useState(0)
  const input = useRef<HTMLInputElement>(null)
  const losses = resetLosses(preview?.counts ?? {})
  useEffect(() => {
    if (!open) return
    const controller = new AbortController()
    previewFinancialReset(workspaceId, controller.signal).then(value => { if (!controller.signal.aborted) { setPreview(value); setLoading(false) } })
      .catch((cause: unknown) => { if (!controller.signal.aborted) { setLoading(false); setError(cause instanceof Error ? cause.message : 'Falha na prévia.') } })
    return () => controller.abort()
  }, [open, workspaceId, revision])
  useEffect(() => { if (preview) input.current?.focus() }, [preview])
  const submit = async (event: React.FormEvent) => {
    event.preventDefault()
    if (busy || !preview || confirmation !== 'APAGAR ORÇAMENTO') return
    setBusy(true); setError(null)
    try { onReset(await resetFinancialWorkspace(workspaceId, confirmation)) }
    catch (cause: unknown) { setError(cause instanceof Error ? cause.message : 'Falha no reset.'); setPreview(null); setConfirmation('') }
    finally { setBusy(false) }
  }
  return <section className="card settings-reset" aria-labelledby="reset-settings-title"><h2 id="reset-settings-title">Resetar orçamento</h2>
    <p><strong>Apaga para sempre</strong> contas, lançamentos, cartões, faturas, previsões, dívidas, metas, objetivos, planos, os parâmetros de cálculo e os dados importados do banco. Não há como desfazer.</p>
    <p>Ficam seu usuário, seu acesso, os vínculos de família, as contas de serviço pessoais e os outros orçamentos.</p>
    {!open && <button type="button" onClick={() => { setOpen(true); setPreview(null); setConfirmation(''); setError(null); setLoading(true) }}>Resetar orçamento</button>}
    {open && <form className="form" onSubmit={submit} aria-busy={busy || loading}>
      <p>Os dados bancários importados (Pluggy: conexões, vínculos e movimentos) também serão apagados; será preciso reconectar o banco depois.</p>
      <p>Categorias e subcategorias personalizadas, editadas ou excluídas voltam ao catálogo padrão (10 de despesa e 4 de receita, com subcategorias), recriado do zero no mesmo momento.</p>
      <p>Backups de infraestrutura podem seguir a política de retenção do ambiente.</p>
      {loading && <p role="status">Consultando impacto…</p>}
      {error && <p role="alert">{error}</p>}
      {error && !preview && <button type="button" disabled={busy} onClick={() => { setError(null); setLoading(true); setRevision(value => value + 1) }}>Recarregar prévia</button>}
      {preview && <><h3>O que será perdido</h3>
        {losses.length === 0 ? <p>Este orçamento não tem dados para apagar.</p> : losses.map(group => <details key={group.title}><summary>{group.title} · {count.format(group.total)} {group.total === 1 ? 'registro' : 'registros'}</summary>
          <dl>{group.items.map(item => <div key={item.label}><dt>{item.label}</dt><dd>{count.format(item.count)}</dd></div>)}</dl></details>)}
        <label>Digite APAGAR ORÇAMENTO<input ref={input} value={confirmation} onChange={event => setConfirmation(event.target.value)} disabled={busy} autoComplete="off" /></label></>}
      <div className="form__actions"><button type="submit" className="button--danger" disabled={!preview || busy || confirmation !== 'APAGAR ORÇAMENTO'}>{busy ? 'Reiniciando…' : 'Apagar dados financeiros'}</button>
      <button type="button" disabled={busy} onClick={() => { setOpen(false); setPreview(null); setConfirmation(''); setError(null) }}>Cancelar</button></div>
      {busy && <p role="status">Aguarde a confirmação do servidor.</p>}
    </form>}
  </section>
}
