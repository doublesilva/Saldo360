import type { FinancialCalendarBalanceDay, FinancialCalendarBalanceResponse } from '../../api/financialCalendar'

// Geometria da evolução do saldo (0–100 nos dois eixos). A altura de cada dia já vem calculada do servidor (`chartPosition`, 0 = maior saldo, 1000 = menor); os valores exibidos
// são sempre o texto exato da API. parseFloat só localiza a linha do zero.

export interface TrendPoint { day: FinancialCalendarBalanceDay & { closingBalance: string }; x: number; y: number }
export interface TrendLabel { point: TrendPoint; kind: 'first' | 'today' | 'minimum' | 'last'; side: 'top' | 'bottom' }
export interface BalanceTrend {
  points: TrendPoint[]; realized: TrendPoint[]; projected: TrendPoint[]; labels: TrendLabel[]
  /** Altura a partir da qual o saldo é negativo: 0 = o mês inteiro; nulo = nenhum dia. */
  belowFrom: number | null
}

/** Distância horizontal mínima (% da largura) entre dois rótulos do mesmo lado, para não se sobreporem nem no celular. */
const LABEL_GAP = 34

export function balanceTrend(balance: FinancialCalendarBalanceResponse, today: string): BalanceTrend | null {
  if (balance.unavailableReason) return null
  const count = balance.days.length
  const points = balance.days.flatMap((day, index): TrendPoint[] => day.closingBalance === null || day.chartPosition === null ? []
    : [{ day: { ...day, closingBalance: day.closingBalance }, x: count < 2 ? 50 : index * 100 / (count - 1), y: day.chartPosition / 10 }])
  if (points.length === 0) return null
  const realized = points.filter(point => point.day.kind === 'Realized')
  const future = points.filter(point => point.day.kind === 'Projected')
  return { points, realized, projected: realized.length > 0 && future.length > 0 ? [realized[realized.length - 1], ...future] : future, labels: labelsOf(points, future, balance.risk.minimumProjectedBalance, today), belowFrom: belowZero(points) }
}

/** Só os pontos que respondem algo: hoje, o menor saldo previsto, o fechamento e o primeiro dia, nessa prioridade. O que colidir com um mais importante fica só na dica e na tabela. */
function labelsOf(points: TrendPoint[], future: TrendPoint[], minimum: string | null, today: string): TrendLabel[] {
  const candidates: (TrendLabel | null)[] = [
    labelFor(points.find(point => point.day.date === today), 'today', 'top'),
    labelFor(future.find(point => point.day.closingBalance === minimum), 'minimum', 'bottom'),
    labelFor(points[points.length - 1], 'last', 'top'),
    labelFor(points[0], 'first', 'top'),
  ]
  const labels: TrendLabel[] = []
  for (const label of candidates) {
    if (!label || labels.some(other => other.point === label.point)) continue
    // O fechamento igual ao menor saldo repetiria o mesmo número.
    if (label.kind === 'last' && labels.some(other => other.kind === 'minimum' && other.point.day.closingBalance === label.point.day.closingBalance)) continue
    if (labels.some(other => other.side === label.side && Math.abs(other.point.x - label.point.x) < LABEL_GAP)) continue
    labels.push(label)
  }
  return labels
}
const labelFor = (point: TrendPoint | undefined, kind: TrendLabel['kind'], side: TrendLabel['side']): TrendLabel | null => point ? { point, kind, side } : null

function belowZero(points: TrendPoint[]): number | null {
  if (!points.some(point => point.day.isNegative)) return null
  if (points.every(point => point.day.isNegative)) return 0
  const values = points.map(point => Number.parseFloat(point.day.closingBalance))
  const top = Math.max(...values), bottom = Math.min(...values)
  return top <= 0 ? 0 : top * 100 / (top - bottom)
}

/** Ponto mais próximo da posição horizontal (% da largura) apontada. */
export function nearestPoint(points: TrendPoint[], x: number): TrendPoint {
  let nearest = points[0]
  for (const point of points) if (Math.abs(point.x - x) < Math.abs(nearest.x - x)) nearest = point
  return nearest
}
