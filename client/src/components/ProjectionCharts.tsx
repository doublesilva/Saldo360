import { useEffect, useRef, useState, type CSSProperties } from 'react'
import type { ProjectionScenarioName } from '../api/projection'
import { formatMonthYear } from '../dates'
import { money } from './monthlyPlanText'
import { shortMonth } from './overview/overviewText'
import { scenarioLabels } from './projectionText'

const W = 640, H = 240, PAD = { left: 12, right: 12, top: 14, bottom: 30 }

export type ChartMonth = { competence: string; pf: { closing: string | null } }
type Point = { index: number; value: number | null; month: ChartMonth }

/** Pixels de tela por unidade do desenho. O SVG escala com a tela (pela largura ou, no limite de altura, pela altura); o texto dentro dele não pode: a escala real deixa os rótulos com 12 px e os espaça para não se sobreporem. */
function useDrawingScale() {
  const ref = useRef<SVGSVGElement>(null)
  const [scale, setScale] = useState<number | null>(null)
  useEffect(() => {
    const element = ref.current
    if (!element || typeof ResizeObserver === 'undefined') return
    const observer = new ResizeObserver(([entry]) => {
      const { width, height } = entry.contentRect
      if (width > 0 && height > 0) setScale(Math.min(width / W, height / H)) // preserveAspectRatio="xMidYMid meet"
    })
    observer.observe(element)
    return () => observer.disconnect()
  }, [])
  return [ref, scale] as const
}
const LABEL_WIDTH = 56

/** Geometria apenas: o texto exibido é sempre o valor exato recebido da API; `null` quebra a linha em vez de virar zero. */
const numeric = (text: string | null) => text === null ? null : Number.parseFloat(text)

/** O zero entra sempre: é a referência da leitura. */
function scale(points: Point[]) {
  const values = points.map(point => point.value).filter((value): value is number => value !== null && Number.isFinite(value))
  let min = Math.min(...values, 0), max = Math.max(...values, 0)
  if (min === max) { min -= 1; max += 1 }
  return { min, max }
}

function segmentsOf(points: Point[], x: (index: number) => number, y: (value: number) => number): string[] {
  const parts: string[] = []
  let current: string[] = []
  for (const point of points) {
    if (point.value === null || !Number.isFinite(point.value)) { if (current.length) parts.push(current.join(' ')); current = []; continue }
    current.push(`${current.length ? 'L' : 'M'}${x(point.index).toFixed(1)} ${y(point.value).toFixed(1)}`)
  }
  if (current.length) parts.push(current.join(' '))
  return parts
}

/**
 * Evolução do saldo no fechamento de cada mês (`pf.closing`), no cenário escolhido, com a referência em zero: abaixo dela, a conta usa o cheque especial.
 * Tocar no desenho abre o mês; quem usa teclado ou leitor de tela tem a mesma escolha na tabela logo abaixo.
 */
export function BalanceChart({ scenario, title = 'Saldo PF no fim de cada mês', selected, onSelect }: { scenario: { name: ProjectionScenarioName; months: ChartMonth[] }; title?: string; selected: string | null; onSelect: (competence: string) => void }) {
  const months = scenario.months
  const count = months.length
  const points = months.map((month, index): Point => ({ index, value: numeric(month.pf.closing), month }))
  const { min, max } = scale(points)
  const x = (index: number) => count <= 1 ? W / 2 : PAD.left + (index / (count - 1)) * (W - PAD.left - PAD.right)
  const y = (value: number) => PAD.top + (1 - (value - min) / (max - min)) * (H - PAD.top - PAD.bottom)
  const [svg, pixelsPerUnit] = useDrawingScale()
  const step = Math.max(1, Math.ceil(count / (pixelsPerUnit === null ? 8 : Math.max(2, Math.floor((W * pixelsPerUnit) / LABEL_WIDTH)))))
  const unit = { '--proj-unit': pixelsPerUnit === null ? 1 : 1 / pixelsPerUnit } as CSSProperties
  const selectedIndex = months.findIndex(month => month.competence === selected)
  const description = 'Abaixo de zero, a conta usa o cheque especial.'
  return <figure className="proj-chart">
    <figcaption><strong>{title}</strong><span className="meta">{description}</span></figcaption>
    <svg ref={svg} style={unit} viewBox={`0 0 ${W} ${H}`} role="img" aria-label={`${title}, ${scenarioLabels[scenario.name]}. ${description} Os valores estão na tabela abaixo.`} preserveAspectRatio="xMidYMid meet">
      <line className="proj-chart__zero" x1={PAD.left} x2={W - PAD.right} y1={y(0)} y2={y(0)} /><text className="proj-chart__axis" x={W - PAD.right} y={y(0) - 4} textAnchor="end">R$ 0</text>
      {selectedIndex >= 0 && <line className="proj-chart__selected" x1={x(selectedIndex)} x2={x(selectedIndex)} y1={PAD.top} y2={H - PAD.bottom} />}
      <g className={`proj-series proj-series--${scenario.name}`}>
        {segmentsOf(points, x, y).map(path => <path key={path} d={path} />)}
        {points.map(point => point.value === null ? null : <circle key={point.index} cx={x(point.index)} cy={y(point.value)} r={point.month.competence === selected ? 5 : 3.2} />)}
      </g>
      {months.map((month, index) => <g key={month.competence}>
        {index % step === 0 && <text className="proj-chart__axis" x={x(index)} y={H - 6} textAnchor={count <= 1 ? 'middle' : index === 0 ? 'start' : index === count - 1 ? 'end' : 'middle'}>{shortMonth(month.competence)}</text>}
        <rect className="proj-chart__hit" x={x(index) - (W / Math.max(count, 1)) / 2} y={PAD.top} width={W / Math.max(count, 1)} height={H - PAD.top - PAD.bottom} onClick={() => onSelect(month.competence)}>
          <title>{`${formatMonthYear(`${month.competence}-01`)}: ${money(month.pf.closing)}`}</title></rect>
      </g>)}
    </svg>
  </figure>
}
