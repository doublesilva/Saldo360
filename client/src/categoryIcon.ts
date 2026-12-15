import type { IconName } from './components/Icon'
import type { FinancialEntry } from './api/financialEntries'

// A ordem decide quando o nome casa com mais de uma regra: "Financiamento do veículo" é veículo, "Serviços digitais" é tecnologia.
const rules: readonly (readonly [RegExp, IconName])[] = [
  [/mercado|\bfeira/, 'cart'],
  [/aliment|refeic|restaurante|delivery|lanche|padaria/, 'food'],
  [/transporte|veiculo|\bcarro|combustivel|deslocamento|estacionamento/, 'car'],
  [/moradia|\bcasa\b|aluguel|condominio|reforma|moveis|energia|\bagua\b/, 'home'],
  [/saude|farmacia|medic|esporte|academia/, 'health'],
  [/educa|escola|\bcurso/, 'school'],
  [/tecnologia|digita|internet|telefon|software|equipamento/, 'device'],
  [/imposto|tribut|seguro|iptu|ipva/, 'document'],
  [/encargo|\bjuros|multa|\biof\b|tarifa|financiamento/, 'percent'],
  [/lazer|viage|passeio|assinatura|roupa|compras|presente|festa/, 'bag'],
  [/rendimento|investimento|receita|recebimento|venda/, 'coin'],
  [/salario|beneficio|servico|contabil|trabalho/, 'work'],
]

const normalize = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase()
const match = (text: string) => rules.find(([pattern]) => pattern.test(normalize(text)))?.[1]

/**
 * Ícone que ajuda a reconhecer a linha. É só apoio visual, deduzido do nome da categoria (a subcategoria vale antes da categoria-mãe):
 * as categorias são do usuário, então um nome desconhecido recebe a etiqueta neutra e o nome por extenso continua na tela.
 */
export function entryIcon(entry: Pick<FinancialEntry, 'type' | 'category'>): IconName {
  if (entry.type === 'Transfer') return 'swap'
  if (entry.type === 'Payment') return 'card'
  if (!entry.category) return 'tag'
  return match(entry.category.name) ?? match(entry.category.path ?? '') ?? 'tag'
}
