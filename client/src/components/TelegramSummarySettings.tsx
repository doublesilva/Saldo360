import { useEffect, useState, type FormEvent } from 'react'
import { toUserMessage } from '../api/apiErrors'
import {
  approveTelegram, getTelegramSummary, rescheduleTelegram, revokeTelegram, sendTelegramNow, startTelegramLink,
  type TelegramFrequency, type TelegramLink, type TelegramSchedule, type TelegramSummary,
} from '../api/telegramSummary'
import { OperationalError, OperationalLoading } from './OperationalFeedback'
import { TelegramValuesSettings } from './TelegramValuesSettings'
import { FormTitle } from './ui/FormTitle'

const weekdays = ['domingo', 'segunda-feira', 'terça-feira', 'quarta-feira', 'quinta-feira', 'sexta-feira', 'sábado']
const dateTime = new Intl.DateTimeFormat('pt-BR', { timeZone: 'America/Sao_Paulo', day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })
const when = (value: string) => dateTime.format(new Date(value)).replace(', ', ' às ')
const defaultSchedule: TelegramSchedule = { frequency: 'Weekly', weekday: 1, dayOfMonth: null, time: '08:00' }
const pollMs = 3000
/** Depois de "Enviar agora", a tela acompanha a entrega por até um minuto. */
const sendChecks = 20

function scheduleText({ frequency, weekday, dayOfMonth, time }: TelegramSchedule): string {
  if (frequency === 'Daily') return `todos os dias, às ${time}`
  return frequency === 'Weekly' ? `toda semana (${weekdays[weekday ?? 0]}), às ${time}` : `todo mês, no dia ${dayOfMonth}, às ${time}`
}

const revokedText: Record<NonNullable<TelegramSummary['revokedReason']>, string> = {
  User: 'O aviso foi cancelado aqui.', Chat: 'O aviso foi cancelado pela conversa no Telegram.',
  ChatBlocked: 'O aviso foi cancelado porque o bot foi bloqueado no Telegram.', TooManyAttempts: 'O pedido foi encerrado depois de várias tentativas com código incorreto.',
  BotChanged: 'O Saldo360 passou a usar outro bot. Vincule sua conversa de novo para voltar a receber.',
}

const deliveryText: Record<NonNullable<TelegramSummary['lastDelivery']>['status'], string> = {
  Pending: 'aguardando nova tentativa', Sending: 'em envio', Sent: 'enviado', Failed: 'não enviado', Cancelled: 'não enviado',
  Uncertain: 'sem confirmação do Telegram; não será repetido, para você não receber em dobro',
}

function deliveryStatus({ status, diagnostic, withValues }: NonNullable<TelegramSummary['lastDelivery']>): string {
  if (status === 'Pending' && diagnostic === null) return 'na fila, sai em instantes'
  return status === 'Sent' ? `enviado, ${withValues ? 'com o resumo' : 'sem o resumo'}` : deliveryText[status]
}

/**
 * Aviso pelo Telegram (FINUX-23). A pessoa escolhe quando receber, abre a conversa pelo link, digita aqui o código que o bot enviou e consente com o texto mostrado.
 * Sem bot no servidor, a seção só aparece para quem ainda tem um aviso ativo e pode querer cancelar.
 */
export function TelegramSummarySettings({ workspaceId }: { workspaceId: string }) {
  const [summary, setSummary] = useState<TelegramSummary | null>(null)
  const [loadError, setLoadError] = useState<unknown>(null)
  const [reload, setReload] = useState(0)
  const [link, setLink] = useState<TelegramLink | null>(null)
  const [editing, setEditing] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    getTelegramSummary(workspaceId, controller.signal).then(value => { if (!controller.signal.aborted) { setSummary(value); setLoadError(null) } })
      .catch((cause: unknown) => { if (!controller.signal.aborted) setLoadError(cause) })
    return () => controller.abort()
  }, [workspaceId, reload])

  // Enquanto a pessoa está no Telegram, a tela percebe sozinha que o link foi aberto ou venceu.
  const waiting = link !== null && summary?.status === 'AwaitingChat'
  useEffect(() => {
    if (!waiting) return
    const timer = setInterval(() => setReload(value => value + 1), pollMs)
    return () => clearInterval(timer)
  }, [waiting])

  const [checks, setChecks] = useState(0)
  const inQueue = summary?.lastDelivery?.status === 'Pending' || summary?.lastDelivery?.status === 'Sending'
  useEffect(() => {
    if (checks === 0 || !inQueue) return
    const timer = setTimeout(() => { setChecks(value => value - 1); setReload(value => value + 1) }, pollMs)
    return () => clearTimeout(timer)
  }, [checks, inQueue])

  const run = async (action: () => Promise<void>) => {
    if (busy) return
    setBusy(true); setError(null)
    try { await action() } catch (cause: unknown) { setError(toUserMessage(cause)); setReload(value => value + 1) } finally { setBusy(false) }
  }
  const start = (schedule: TelegramSchedule) => run(async () => { setLink(await startTelegramLink(workspaceId, schedule)); setSummary(await getTelegramSummary(workspaceId)) })
  const sendNow = () => run(async () => { setSummary(await sendTelegramNow(workspaceId)); setChecks(sendChecks) })
  const cancel = () => run(async () => { setSummary(await revokeTelegram(workspaceId)); setLink(null); setEditing(false) })

  if (summary && !summary.available && summary.status !== 'Active') return null
  const status = summary?.status ?? null
  const inProgress = status === 'AwaitingChat' || status === 'AwaitingApproval'
  return <section className="card" aria-labelledby="telegram-title" aria-busy={busy}>
    <h3 id="telegram-title">Aviso pelo Telegram</h3>
    {!summary && loadError === null && <OperationalLoading>Carregando o aviso pelo Telegram…</OperationalLoading>}
    {!summary && loadError !== null && <OperationalError error={loadError} onRetry={() => { setLoadError(null); setReload(value => value + 1) }} />}
    {summary && <>
      {status === null && <p>Receba um lembrete para ver seu resumo. A mensagem só avisa que o resumo está disponível; as informações dele só seguem se você autorizar depois.</p>}
      {status === 'Revoked' && summary.revokedReason && <p role="status">{revokedText[summary.revokedReason]} Nenhuma mensagem será enviada.</p>}
      {status === 'Expired' && <p role="status">O pedido venceu antes de ser confirmado. Gere outro link para continuar.</p>}
      {(status === null || status === 'Revoked' || status === 'Expired') &&
        <ScheduleForm key="novo" initial={summary.schedule ?? defaultSchedule} submit="Vincular Telegram" busy={busy} onSubmit={start} />}

      {status === 'AwaitingChat' && <div role="status">
        {link ? <p>Abra a conversa e toque em <strong>Iniciar</strong>. O bot enviará um código para você digitar aqui. O link vale até {when(link.expiresAt)}.</p>
          : <p>Há um pedido de vínculo em aberto. Por segurança, o link não é mostrado de novo.</p>}
        {link && <p><a href={link.url} target="_blank" rel="noreferrer">Abrir o Telegram</a></p>}
      </div>}
      {status === 'AwaitingApproval' && <ApproveForm summary={summary} busy={busy} onSubmit={code => run(async () => { setSummary(await approveTelegram(workspaceId, code, summary.contentVersion)); setLink(null) })} />}
      {inProgress && <div className="form__actions">
        {status === 'AwaitingChat' && !link && <button type="button" disabled={busy} onClick={() => void start(summary.schedule ?? defaultSchedule)}>Gerar novo link</button>}
        <button type="button" disabled={busy} onClick={() => void cancel()}>Desistir do vínculo</button>
      </div>}

      {status === 'Active' && <>
        <p><strong>Ativo:</strong> {summary.schedule && scheduleText(summary.schedule)}, no horário de Brasília.</p>
        {summary.available ? summary.nextRunAt && <p>Próximo aviso: {when(summary.nextRunAt)}.</p> : <p role="note">O envio está desligado neste servidor. Você ainda pode cancelar o aviso.</p>}
        {summary.lastDelivery && <p className="meta" role="status">Último aviso, de {when(summary.lastDelivery.dueAt)}: {deliveryStatus(summary.lastDelivery)}.</p>}
        {editing ? <>
          <FormTitle as="h4">Mudar o horário</FormTitle>
          <ScheduleForm initial={summary.schedule ?? defaultSchedule} submit="Salvar horário" busy={busy} onCancel={() => setEditing(false)}
            onSubmit={schedule => run(async () => { setSummary(await rescheduleTelegram(workspaceId, schedule)); setEditing(false) })} />
        </> : <div className="form__actions settings-integration__actions">
          {summary.available && <button type="button" disabled={busy || inQueue} onClick={() => void sendNow()}>Enviar agora</button>}
          <button type="button" disabled={busy} onClick={() => setEditing(true)}>Mudar o horário</button>
          <button type="button" disabled={busy} onClick={() => void cancel()}>Cancelar aviso</button>
        </div>}
        {(summary.available || summary.values) && <TelegramValuesSettings workspaceId={workspaceId} summary={summary} onChange={setSummary} />}
        <p className="meta">Você também pode cancelar o aviso enviando /parar na conversa.</p>
      </>}
      {error && <p className="field-error" role="alert">{error}</p>}
    </>}
  </section>
}

function ScheduleForm({ initial, submit, busy, onSubmit, onCancel }: {
  initial: TelegramSchedule; submit: string; busy: boolean; onSubmit: (schedule: TelegramSchedule) => Promise<void>; onCancel?: () => void
}) {
  const [frequency, setFrequency] = useState<TelegramFrequency>(initial.frequency)
  const [weekday, setWeekday] = useState(initial.weekday ?? 1)
  const [dayOfMonth, setDayOfMonth] = useState(initial.dayOfMonth ?? 1)
  const [time, setTime] = useState(initial.time)
  const send = (event: FormEvent) => {
    event.preventDefault()
    void onSubmit({ frequency, weekday: frequency === 'Weekly' ? weekday : null, dayOfMonth: frequency === 'Monthly' ? dayOfMonth : null, time })
  }
  return <form className="form inline-form" onSubmit={send}>
    <label>Frequência<select value={frequency} onChange={event => setFrequency(event.target.value as TelegramFrequency)}>
      <option value="Daily">Todos os dias</option><option value="Weekly">Toda semana</option><option value="Monthly">Todo mês</option>
    </select></label>
    {frequency === 'Weekly' && <label>Dia da semana<select value={weekday} onChange={event => setWeekday(Number(event.target.value))}>
      {weekdays.map((name, index) => <option key={name} value={index}>{name}</option>)}
    </select></label>}
    {frequency === 'Monthly' && <label>Dia do mês<select value={dayOfMonth} onChange={event => setDayOfMonth(Number(event.target.value))}>
      {Array.from({ length: 28 }, (_, index) => <option key={index + 1} value={index + 1}>{index + 1}</option>)}
    </select></label>}
    <label>Horário de Brasília<input type="time" required value={time} onChange={event => setTime(event.target.value)} /></label>
    <div className="form__actions"><button type="submit" className="button--primary" disabled={busy || !time}>{submit}</button>
      {onCancel && <button type="button" disabled={busy} onClick={onCancel}>Voltar</button>}</div>
  </form>
}

function ApproveForm({ summary, busy, onSubmit }: { summary: TelegramSummary; busy: boolean; onSubmit: (code: string) => Promise<void> }) {
  const [code, setCode] = useState('')
  const [consent, setConsent] = useState(false)
  return <form className="form" onSubmit={event => { event.preventDefault(); if (consent && code.length === 6) void onSubmit(code) }}>
    <FormTitle as="h4">Confirme o vínculo</FormTitle>
    <p>Digite o código de seis números que o bot enviou a você.</p>
    <label>Código do Telegram<input inputMode="numeric" autoComplete="one-time-code" maxLength={6} value={code} onChange={event => setCode(event.target.value.replace(/\D/g, ''))} /></label>
    <p>Mensagem que será enviada {summary.schedule && scheduleText(summary.schedule)}:</p>
    <blockquote className="telegram-preview">{summary.preview}</blockquote>
    <label className="checkbox telegram-consent"><input type="checkbox" checked={consent} onChange={event => setConsent(event.target.checked)} />Quero receber esta mensagem pelo Telegram. Posso cancelar quando quiser.</label>
    <div className="form__actions"><button type="submit" className="button--primary" disabled={busy || !consent || code.length !== 6}>Ativar aviso</button></div>
  </form>
}
