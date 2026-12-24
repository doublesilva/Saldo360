import { useEffect, useState, type FormEvent } from 'react'
import { archiveAsset, createAsset, removeValuation, updateAsset, valueAsset, type Asset, type AssetType } from '../../api/netWorth'
import { toUserMessage } from '../../api/apiErrors'
import { todayInSaoPaulo } from '../../dates'
import { formatBrlDecimal, formatDate, parseAmount } from '../../money'
import { FormTitle } from '../ui/FormTitle'
import { assetTypeLabels } from './netWorthText'

/**
 * Cadastrar um bem ou abrir um já cadastrado, em painel lateral: Esc ou "Fechar" saem sem salvar. O valor de um bem nunca é editado no lugar: cada avaliação tem a sua data e as
 * anteriores continuam na lista.
 */
export function AssetPanel({ workspaceId, asset, onChanged, onClose }: { workspaceId: string; asset?: Asset; onChanged: (close: boolean) => void; onClose: () => void }) {
  const [name, setName] = useState(asset?.name ?? '')
  const [type, setType] = useState<AssetType>(asset?.type ?? 'RealEstate')
  const [paidOff, setPaidOff] = useState(asset?.isPaidOff ?? false)
  const [amount, setAmount] = useState('')
  const [date, setDate] = useState(todayInSaoPaulo())
  const [removing, setRemoving] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') onClose() }
    window.addEventListener('keydown', onKey); return () => window.removeEventListener('keydown', onKey)
  }, [onClose])

  const run = async (action: () => Promise<unknown>, close: boolean) => {
    if (busy) return
    setBusy(true); setError(null)
    try { await action(); if (!close) { setAmount(''); setBusy(false) } onChanged(close) } catch (cause) { setError(toUserMessage(cause)); setBusy(false) }
  }
  const details = { name, type, isPaidOff: financeable(type) && paidOff }
  const submitValue = (event: FormEvent) => {
    event.preventDefault()
    const parsed = parseAmount(amount)
    if (parsed.kind !== 'ok') { setError(parsed.kind === 'invalid' ? parsed.message : 'Informe o valor do bem.'); return }
    const value = { amount: parsed.text, referenceDate: date }
    void run(() => asset ? valueAsset(workspaceId, asset.id, value) : createAsset(workspaceId, { ...details, ...value }), !asset)
  }

  const identity = <>
    <label htmlFor="asset-name">Nome</label><input id="asset-name" value={name} maxLength={160} onChange={event => setName(event.target.value)} required />
    <label htmlFor="asset-type">Tipo</label>
    <select id="asset-type" value={type} onChange={event => setType(event.target.value as AssetType)}>{Object.entries(assetTypeLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select>
    {financeable(type) && <label className="asset-paid-off"><input type="checkbox" checked={paidOff} onChange={event => setPaidOff(event.target.checked)} /> Está quitado, sem financiamento</label>}
  </>
  const valuation = <>
    <label htmlFor="asset-amount">Quanto vale</label><input id="asset-amount" value={amount} onChange={event => setAmount(event.target.value)} inputMode="decimal" required aria-describedby="asset-amount-help" />
    <p id="asset-amount-help" className="meta">Informe o valor inteiro do bem, sem descontar o financiamento: o que falta pagar fica em Dívidas.</p>
    <label htmlFor="asset-date">Data da avaliação</label><input id="asset-date" type="date" value={date} max={todayInSaoPaulo()} onChange={event => setDate(event.target.value)} required />
  </>
  const failure = error && <p className="field-error" role="alert">{error}</p>

  return <aside className="goals__panel" role="dialog" aria-modal="false" aria-labelledby="asset-panel-title" aria-busy={busy}>
    <FormTitle as="h3" id="asset-panel-title">{asset ? asset.name : 'Novo bem'}</FormTitle>
    {!asset ? <form className="form" onSubmit={submitValue}>{identity}{valuation}{failure}
      <div className="form__actions"><button type="submit" className="button--primary" disabled={busy}>{busy ? 'Salvando…' : 'Cadastrar bem'}</button><button type="button" onClick={onClose}>Cancelar</button></div>
    </form> : <>
      {failure}
      <form className="form" onSubmit={submitValue}><h4>Nova avaliação</h4>{valuation}
        <div className="form__actions"><button type="submit" className="button--primary" disabled={busy}>Salvar avaliação</button><button type="button" onClick={onClose}>Fechar</button></div></form>
      <h4>Avaliações informadas</h4>
      <ul className="asset-valuations">{asset.valuations.map(item => <li key={item.id}><span>{formatDate(item.referenceDate)}</span><span>{formatBrlDecimal(item.amount)}</span>
        {asset.valuations.length > 1 && <button type="button" className="button--link" disabled={busy} aria-label={`Apagar avaliação de ${formatDate(item.referenceDate)}`} onClick={() => void run(() => removeValuation(workspaceId, asset.id, item.id), false)}>Apagar</button>}</li>)}</ul>
      <details><summary>Editar ou remover o bem</summary>
        <form className="form" onSubmit={event => { event.preventDefault(); void run(() => updateAsset(workspaceId, asset.id, details), true) }}>{identity}
          <div className="form__actions"><button type="submit" disabled={busy}>Salvar dados do bem</button></div></form>
        {removing ? <div className="asset-remove" role="group" aria-label="Confirmar remoção"><p>Remover {asset.name} do patrimônio? Os meses já guardados no histórico não mudam.</p>
          <div className="form__actions"><button type="button" className="button--danger" disabled={busy} onClick={() => void run(() => archiveAsset(workspaceId, asset.id), true)}>Remover bem</button><button type="button" onClick={() => setRemoving(false)}>Manter</button></div></div>
          : <button type="button" className="button--link" onClick={() => setRemoving(true)}>Vendi ou não tenho mais este bem</button>}
      </details></>}
  </aside>
}

/** Só imóvel e veículo costumam ter financiamento: nos outros, perguntar se está quitado não faz sentido. */
const financeable = (type: AssetType) => type === 'RealEstate' || type === 'Vehicle'
