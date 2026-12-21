import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { Tag } from './Tag'

afterEach(cleanup)

describe('Tag', () => {
  it('é neutra por padrão e só ganha cor para atenção ou problema', () => {
    render(<><Tag>Paga</Tag><Tag tone="warning">Parcial</Tag><Tag tone="danger" title="Situação">Vencida</Tag><Tag tone="neutral" className="extra">Manual</Tag></>)
    expect(screen.getByText('Paga').className).toBe('tag')
    expect(screen.getByText('Parcial').className).toBe('tag tag--warning')
    expect(screen.getByText('Vencida').className).toBe('tag tag--danger')
    expect(screen.getByText('Vencida').getAttribute('title')).toBe('Situação')
    expect(screen.getByText('Manual').className).toBe('tag extra')
  })
})
