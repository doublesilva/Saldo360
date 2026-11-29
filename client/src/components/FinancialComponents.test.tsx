import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { FinancialAmount } from './FinancialAmount'
import { FinancialMetric } from './FinancialMetric'
import { OperationalEmpty, OperationalError, OperationalLoading, OperationalPartial, OperationalUnavailable } from './OperationalFeedback'

// FINUX-30 — vitrine executável dos componentes financeiros: os cinco estados e a leitura de valores.
afterEach(cleanup)

describe('Componentes financeiros padronizados', () => {
  it('exibe BRL com centavos, valor longo e negativo sem perder precisão', () => {
    render(<><FinancialAmount value="29999999999999.97" /><FinancialAmount value="-1300.00" /></>)
    expect(screen.getByText('R$ 29.999.999.999.999,97')).toBeTruthy()
    expect(screen.getByText('-R$ 1.300,00').getAttribute('data-tone')).toBe('negative')
  })

  it('distingue zero de indisponível', () => {
    render(<><FinancialAmount value="0.00" /><FinancialAmount value={null} /></>)
    expect(screen.getByText('R$ 0,00').hasAttribute('data-unavailable')).toBe(false)
    expect(screen.getByText('Indisponível').hasAttribute('data-unavailable')).toBe(true)
  })

  it('identifica a natureza do valor com texto', () => {
    render(<>
      <FinancialMetric label="Caixa" value="10.00" kind="own-balance" />
      <FinancialMetric label="Cheque especial" value="500.00" kind="limit" />
      <FinancialMetric label="Receitas" value="20.00" kind="realized" tone="income" />
      <FinancialMetric label="Fechamento" value="5.00" kind="projected" />
    </>)
    for (const text of ['Saldo próprio', 'Limite do banco', 'Realizado', 'Projetado']) expect(screen.getByText(text)).toBeTruthy()
  })

  it('mostra carregamento, vazio, erro, dado parcial e indisponível com rótulo', () => {
    render(<>
      <OperationalLoading>Carregando o saldo</OperationalLoading>
      <OperationalEmpty>Nenhum lançamento no período.</OperationalEmpty>
      <OperationalError error="Não foi possível carregar." onRetry={() => undefined} />
      <OperationalPartial>Falta a fatura do cartão.</OperationalPartial>
      <OperationalUnavailable>Sem saldo conciliado na data.</OperationalUnavailable>
    </>)
    expect(screen.getByText('Carregando o saldo').getAttribute('aria-busy')).toBe('true')
    expect(screen.getByText('Nenhum lançamento no período.')).toBeTruthy()
    expect(screen.getByRole('alert').textContent).toContain('Não foi possível')
    expect(screen.getByText('Dado parcial.')).toBeTruthy()
    expect(screen.getByText('Indisponível.')).toBeTruthy()
  })

  it('indicador parcial e indisponível não se apresenta como zero', () => {
    render(<FinancialMetric label="Menor saldo projetado" value={null} kind="projected" partial />)
    expect(screen.getByText('Indisponível')).toBeTruthy()
    expect(screen.getByText('Dado parcial').getAttribute('role')).toBe('note')
    expect(screen.queryByText(/R\$ 0,00/)).toBeNull()
  })
})
