import { useEffect, useState } from 'react'
import type { CategoryType } from '../api/categories'
import { bankScheduleLabel, getFinancialCalendar, type FinancialCalendarItem } from '../api/financialCalendar'
import { addCalendarMonths, endOfMonth, formatDayLabel, formatMonthYear, startOfMonth } from '../dates'
import { formatBrlDecimal } from '../money'
import { Tag } from './ui/Tag'

type NextMonth = { key: string; items: FinancialCalendarItem[] } | { key: string; failed: true }

const byDate = (a: FinancialCalendarItem, b: FinancialCalendarItem) => a.date.localeCompare(b.date)
const isUpcoming = (item: FinancialCalendarItem) => item.status === 'Pending' || item.status === 'NeedsReview'
const hasDetails = (item: FinancialCalendarItem) => item.source !== 'Transfer' && item.source !== 'PendingBankDebit' && item.source !== 'OverdraftCharge'

/**
 * O que ainda está em aberto no mês, do mais próximo ao mais distante; os vencidos ficam numa linha própria. Quando nada mais vence no mês atual, consulta o
 * mês seguinte, para que o próximo compromisso apareça também nos últimos dias do mês. Situação, data e valor são os da API.
 */
export function FinancialCalendarUpcoming({ workspaceId, month, today, accountId, type, items, settled, limit, refreshKey, onOpen }: {
  workspaceId: string; month: string; today: string; accountId: string; type: CategoryType | ''; items: FinancialCalendarItem[]
  /** Falso enquanto os débitos do banco ainda carregam: não dá para afirmar que o mês acabou. */
  settled: boolean
  limit: number; refreshKey: number; onOpen: (item: FinancialCalendarItem, trigger: HTMLButtonElement) => void
}) {
  const [expanded, setExpanded] = useState(false)
  const [next, setNext] = useState<NextMonth | null>(null)
  const isCurrent = month === startOfMonth(today)
  const thisMonth = items.filter(isUpcoming).sort(byDate)
  const overdue = items.filter(item => item.status === 'Overdue').sort(byDate)
  const nextFrom = addCalendarMonths(month, 1)
  const key = `${workspaceId}|${nextFrom}|${accountId}|${type}|${refreshKey}`
  const needsNext = isCurrent && settled && thisMonth.length === 0

  useEffect(() => {
    if (!needsNext) return
    const controller = new AbortController()
    getFinancialCalendar(workspaceId, nextFrom, endOfMonth(nextFrom), { accountId: accountId || undefined, type: type || undefined }, controller.signal)
      .then(data => { if (!controller.signal.aborted) setNext({ key, items: data.items.filter(isUpcoming).sort(byDate) }) })
      .catch(() => { if (!controller.signal.aborted) setNext({ key, failed: true }) })
    return () => controller.abort()
  }, [needsNext, workspaceId, nextFrom, accountId, type, key])

  const loadedNext = needsNext && next?.key === key ? next : null
  const upcoming = loadedNext && 'items' in loadedNext ? loadedNext.items : thisMonth
  if (!isCurrent && upcoming.length === 0 && overdue.length === 0) return null
  const shown = expanded ? upcoming : upcoming.slice(0, limit)

  return <section className="calendar-upcoming" aria-labelledby="calendar-upcoming-title">
    <h2 id="calendar-upcoming-title">Próximos compromissos</h2>
    {overdue.length > 0 && <details className="calendar-upcoming__overdue">
      <summary>{overdue.length === 1 ? '1 vencido neste mês' : `${overdue.length} vencidos neste mês`}</summary>
      <UpcomingList items={overdue} today={today} onOpen={onOpen} />
    </details>}
    {needsNext && <p className="meta">Nada mais em aberto em {formatMonthYear(month).toLowerCase()}.{!loadedNext ? ' Consultando o próximo mês…'
      : 'failed' in loadedNext ? ' Não foi possível consultar o próximo mês.'
        : loadedNext.items.length === 0 ? ` Nem em ${formatMonthYear(nextFrom).toLowerCase()}.` : ' Do próximo mês:'}</p>}
    {!needsNext && upcoming.length === 0 && settled && <p className="meta">Nada em aberto em {formatMonthYear(month).toLowerCase()}.</p>}
    {shown.length > 0 && <UpcomingList items={shown} today={today} onOpen={onOpen} />}
    {upcoming.length > limit && <button type="button" className="button--link" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
      {expanded ? 'Mostrar menos' : `Ver mais ${upcoming.length - limit}`}</button>}
  </section>
}

function UpcomingList({ items, today, onOpen }: { items: FinancialCalendarItem[]; today: string; onOpen: (item: FinancialCalendarItem, trigger: HTMLButtonElement) => void }) {
  return <ul className="calendar-upcoming__list">{items.map(item => {
    const scheduled = bankScheduleLabel(item, today)
    return <li key={`${item.source}-${item.id}`}>
      <span className="calendar-upcoming__name">{hasDetails(item)
        ? <button type="button" className="button--link" onClick={event => onOpen(item, event.currentTarget)}>{item.description}</button>
        : item.description}</span>
      <strong className={item.type === 'Income' ? 'amount amount--income' : 'amount'}>{item.type === 'Income' ? '+' : '−'}{formatBrlDecimal(item.amount)}</strong>
      <span className="meta">{formatDayLabel(item.date, today)} · {item.account?.name ?? 'Sem conta atribuída'}
        {item.source === 'OverdraftCharge' && ' · estimativa'}{item.source === 'Transfer' && ' · transferência'}</span>
      {scheduled ? <Tag>{scheduled}</Tag> : item.status === 'NeedsReview' && <Tag tone="warning">A revisar</Tag>}
    </li>
  })}</ul>
}
