import { cleanup, render } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { ProjectionScenario } from '../api/projection'
import { BalanceChart } from './ProjectionCharts'

// Dados sintéticos: só a geometria importa aqui.
const scenarios = [{
  name: 'Current',
  months: Array.from({ length: 12 }, (_, index) => ({ competence: `2027-${String(index + 1).padStart(2, '0')}`, pf: { closing: (1000 - index * 350).toFixed(2) } })),
}] as unknown as ProjectionScenario[]

const measured = (width: number, height: number) => {
  vi.stubGlobal('ResizeObserver', class {
    readonly callback: ResizeObserverCallback
    constructor(callback: ResizeObserverCallback) { this.callback = callback }
    observe() { this.callback([{ contentRect: { width, height } } as ResizeObserverEntry], this as unknown as ResizeObserver) }
    disconnect() {}
  })
}

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

describe('rótulos do eixo do gráfico da projeção (FINUX-51)', () => {
  it('compensam a escala do desenho para ficar com 12 px na tela e se espaçam pela largura real', () => {
    measured(320, 120) // 640×240 desenhado na metade: cada unidade vale 0,5 px
    const { container } = render(<BalanceChart scenarios={scenarios} selected="2027-03" onSelect={() => {}} />)
    const svg = container.querySelector('svg')!
    expect(svg.style.getPropertyValue('--proj-unit')).toBe('2')
    const months = [...svg.querySelectorAll('.proj-chart__axis')].map(label => label.textContent).filter(text => text !== 'R$ 0')
    expect(months).toHaveLength(4) // 320 px cabem 5 rótulos de 56 px: um a cada 3 meses
  })

  it('no limite de altura, a escala vem da altura e não da largura', () => {
    measured(1248, 288) // largura sobra; altura limita a 1,2 px por unidade
    const { container } = render(<BalanceChart scenarios={scenarios} selected="2027-03" onSelect={() => {}} />)
    const svg = container.querySelector('svg')!
    expect(Number(svg.style.getPropertyValue('--proj-unit'))).toBeCloseTo(1 / 1.2)
    const axis = [...svg.querySelectorAll('.proj-chart__axis')].filter(label => label.textContent !== 'R$ 0')
    expect(axis).toHaveLength(12)
    expect(axis[0].getAttribute('text-anchor')).toBe('start')
    expect(axis.at(-1)!.getAttribute('text-anchor')).toBe('end')
  })
})
