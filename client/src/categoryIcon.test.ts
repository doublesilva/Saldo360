import { describe, expect, it } from 'vitest'
import { entryIcon } from './categoryIcon'

const expense = (name: string, path: string | null = null) => entryIcon({ type: 'Expense', category: { id: 'c', name, path } })

describe('entryIcon', () => {
  it.each([
    ['Mercado e feira', 'cart'], ['Refeições fora e delivery', 'food'], ['Financiamento do veículo', 'car'], ['Aluguel e financiamento', 'home'],
    ['Farmácia e cuidados pessoais', 'health'], ['Cursos e formação', 'school'], ['Software e serviços digitais', 'device'], ['Impostos PF', 'document'], ['Tributos', 'document'],
    ['Juros e multas', 'percent'], ['Assinaturas e clubes', 'bag'], ['Rendimentos financeiros', 'coin'], ['Salário', 'work'],
  ])('%s → %s', (name, icon) => expect(expense(name)).toBe(icon))

  it('a subcategoria vale antes da mãe, que só decide quando a subcategoria não diz nada', () => {
    expect(expense('Mercado e feira', 'Alimentação / Mercado e feira')).toBe('cart')
    expect(expense('Outros', 'Saúde e bem-estar / Outros')).toBe('health')
  })

  it('nome desconhecido ou sem categoria recebe a etiqueta neutra; transferência e pagamento têm ícone próprio', () => {
    expect(expense('Recursos diversos')).toBe('tag')
    expect(entryIcon({ type: 'Expense', category: null })).toBe('tag')
    expect(entryIcon({ type: 'Transfer', category: null })).toBe('swap')
    expect(entryIcon({ type: 'Payment', category: null })).toBe('card')
  })
})
