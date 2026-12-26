import { useState, type FormEvent } from 'react'
import { toUserMessage } from '../api/apiErrors'
import { allowTelegramValues, previewTelegramValues, removeTelegramValues, telegramIndicators, type TelegramIndicator, type TelegramSummary, type TelegramValuesPreview } from '../api/telegramSummary'
import { FormTitle } from './ui/FormTitle'

const labels: Record<TelegramIndicator, string> = {
  FinancialHealth: 'Saúde financeira', Budget: 'Orçamento mensal', MonthClosing: 'Fechamento projetado', OverdraftExit: 'Saída do cheque especial', Attention: 'Atenção para hoje',
}

/** Resumo na mensagem (FINUX-23): consentimento separado do aviso, dado depois de ver a mensagem com os valores de agora. */
export function TelegramValuesSettings({ workspaceId, summary, onChange }: { workspaceId: string; summary: TelegramSummary; onChange: (summary: TelegramSummary) => void }) {
  const [editing, setEditing] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const values = summary.values
  const run = async (action: () => Promise<void>) => {
    if (busy) return
    setBusy(true); setError(null)
    try { await action() } catch (cause: unknown) { setError(toUserMessage(cause)) } finally { setBusy(false) }
  }

  return <div className="telegram-values" aria-busy={busy}>
    {!editing && <>
      <h4>Resumo na mensagem</h4>
      {!values && <p>Hoje a mensagem só avisa que o resumo está disponível.</p>}
      {values && !values.paused && <p><strong>Incluídos:</strong> {values.indicators.map(indicator => labels[indicator].toLowerCase()).join(', ')}.</p>}
      {values?.paused && <p role="status">O resumo está suspenso porque a conta principal ou o modelo da mensagem mudou. Veja a nova prévia para voltar a recebê-lo.</p>}
      <div className="form__actions">
        {summary.available && <button type="button" disabled={busy} onClick={() => setEditing(true)}>{values ? 'Rever o resumo' : 'Incluir o resumo'}</button>}
        {values && <button type="button" disabled={busy} onClick={() => void run(async () => onChange(await removeTelegramValues(workspaceId)))}>Parar de enviar o resumo</button>}
      </div>
    </>}
    {editing && <ValuesForm initial={values?.indicators.length ? values.indicators : [...telegramIndicators]} busy={busy} onCancel={() => { setEditing(false); setError(null) }}
      onPreview={async indicators => { let preview: TelegramValuesPreview | null = null; await run(async () => { preview = await previewTelegramValues(workspaceId, indicators) }); return preview }}
      onAllow={(indicators, preview) => run(async () => { onChange(await allowTelegramValues(workspaceId, indicators, preview)); setEditing(false) })} />}
    {error && <p className="field-error" role="alert">{error}</p>}
  </div>
}

function ValuesForm({ initial, busy, onCancel, onPreview, onAllow }: {
  initial: TelegramIndicator[]; busy: boolean; onCancel: () => void
  onPreview: (indicators: TelegramIndicator[]) => Promise<TelegramValuesPreview | null>; onAllow: (indicators: TelegramIndicator[], preview: TelegramValuesPreview) => Promise<void>
}) {
  const [chosen, setChosen] = useState<TelegramIndicator[]>(initial)
  const [preview, setPreview] = useState<TelegramValuesPreview | null>(null)
  const [consent, setConsent] = useState(false)
  // Outra escolha pede outra prévia: o consentimento vale só para o que foi mostrado.
  const toggle = (indicator: TelegramIndicator) => {
    setChosen(telegramIndicators.filter(item => item === indicator ? !chosen.includes(item) : chosen.includes(item)))
    setPreview(null); setConsent(false)
  }
  const submit = async (event: FormEvent) => {
    event.preventDefault()
    if (preview) { if (consent) await onAllow(chosen, preview) } else if (chosen.length > 0) setPreview(await onPreview(chosen))
  }
  return <form className="form" onSubmit={event => void submit(event)}>
    <FormTitle as="h4">Resumo na mensagem</FormTitle>
    <fieldset disabled={busy}><legend>O que incluir</legend>
      {telegramIndicators.map(indicator => <label key={indicator} className="checkbox telegram-consent"><input type="checkbox" checked={chosen.includes(indicator)} onChange={() => toggle(indicator)} />{labels[indicator]}</label>)}
    </fieldset>
    {preview && <>
      <p role="status">Com os dados de agora, a mensagem seria esta. Os valores mudam a cada envio.</p>
      <blockquote className="telegram-preview">{preview.text}</blockquote>
      {preview.buttons.length > 0 && <p className="meta">Botões abaixo da mensagem: {preview.buttons.join(' e ')}.</p>}
      <p className="meta">A mensagem fica guardada na conversa e nos servidores do Telegram. Parar de enviar não apaga as que você já recebeu.</p>
      <label className="checkbox telegram-consent"><input type="checkbox" checked={consent} onChange={event => setConsent(event.target.checked)} />Autorizo enviar este resumo, com meu primeiro nome, pelo Telegram. Posso parar quando quiser.</label>
    </>}
    <div className="form__actions">
      <button type="submit" className="button--primary" disabled={busy || chosen.length === 0 || (preview !== null && !consent)}>{preview ? 'Receber este resumo' : 'Ver prévia'}</button>
      <button type="button" disabled={busy} onClick={onCancel}>Voltar</button>
    </div>
  </form>
}
