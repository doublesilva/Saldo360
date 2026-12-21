import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it } from 'vitest'
import { Segmented } from './Segmented'
import { TabPanel, Tabs } from './Tabs'

afterEach(cleanup)
const items = [['a', 'Primeira'], ['b', 'Segunda'], ['c', 'Terceira']] as const

function TabsHarness() {
  const [value, setValue] = useState<'a' | 'b' | 'c'>('a')
  return <><Tabs label="Seções" idPrefix="t" items={items} value={value} onChange={setValue} /><TabPanel idPrefix="t" value={value}>Painel {value}</TabPanel></>
}

function SegmentedHarness({ initial = 'a' as 'a' | 'b' | 'c' | 'x' }) {
  const [value, setValue] = useState<string>(initial)
  return <><Segmented label="Visão" options={items} value={value as 'a'} onChange={setValue} /><p>Visão {value}</p></>
}

describe('Tabs', () => {
  it('liga cada aba ao painel e só a escolhida entra na ordem do Tab', () => {
    render(<TabsHarness />)
    const tabs = screen.getAllByRole('tab')
    expect(screen.getByRole('tablist', { name: 'Seções' })).toBeTruthy()
    expect(tabs.map(tab => [tab.getAttribute('aria-selected'), tab.tabIndex])).toEqual([['true', 0], ['false', -1], ['false', -1]])
    const panel = screen.getByRole('tabpanel', { name: 'Primeira' })
    expect(panel.textContent).toBe('Painel a')
    expect(tabs.every(tab => tab.getAttribute('aria-controls') === panel.id)).toBe(true)
    fireEvent.click(screen.getByRole('tab', { name: 'Terceira' }))
    expect(screen.getByRole('tabpanel', { name: 'Terceira' }).textContent).toBe('Painel c')
  })

  it('setas, Home e End trocam de aba, dão a volta e levam o foco junto', () => {
    render(<TabsHarness />)
    const first = screen.getByRole('tab', { name: 'Primeira' })
    first.focus()
    fireEvent.keyDown(first, { key: 'ArrowLeft' })
    expect(document.activeElement).toBe(screen.getByRole('tab', { name: 'Terceira', selected: true }))
    fireEvent.keyDown(document.activeElement!, { key: 'ArrowRight' })
    expect(document.activeElement).toBe(screen.getByRole('tab', { name: 'Primeira', selected: true }))
    fireEvent.keyDown(document.activeElement!, { key: 'End' })
    expect(screen.getByRole('tab', { name: 'Terceira' }).getAttribute('aria-selected')).toBe('true')
    fireEvent.keyDown(document.activeElement!, { key: 'Home' })
    expect(document.activeElement).toBe(screen.getByRole('tab', { name: 'Primeira', selected: true }))
    fireEvent.keyDown(document.activeElement!, { key: 'Enter' })
    expect(screen.getByRole('tabpanel').textContent).toBe('Painel a')
  })
})

describe('Segmented', () => {
  it('é um grupo de opções nomeado, com uma só marcada, e troca pelo clique', () => {
    render(<SegmentedHarness />)
    const group = screen.getByRole('radiogroup', { name: 'Visão' })
    const radios = screen.getAllByRole('radio') as HTMLInputElement[]
    expect(group.contains(radios[0])).toBe(true)
    expect(radios.map(radio => radio.checked)).toEqual([true, false, false])
    expect(new Set(radios.map(radio => radio.name)).size).toBe(1)
    fireEvent.click(screen.getByLabelText('Segunda'))
    expect(screen.getByText('Visão b')).toBeTruthy()
    expect((screen.getByRole('radio', { name: 'Segunda' }) as HTMLInputElement).checked).toBe(true)
  })

  it('valor fora das opções deixa nenhuma marcada', () => {
    render(<SegmentedHarness initial="x" />)
    expect((screen.getAllByRole('radio') as HTMLInputElement[]).some(radio => radio.checked)).toBe(false)
  })
})
