/** Como ler a lista de cada indicador, quando o nome dele não basta. */
export const indicatorIntro: Record<string, string> = {
  MinimumBalance: 'Do saldo de hoje até o dia do menor saldo. As saídas aparecem com sinal negativo.',
  ProjectedClosing: 'Do saldo de partida até o fim do mês. As saídas aparecem com sinal negativo.',
  CashResult: 'Tudo o que entra e sai da conta no mês. As saídas aparecem com sinal negativo.',
  OwnFunds: 'Do saldo de hoje até o dia do menor saldo, sem contar receitas estimadas. As saídas aparecem com sinal negativo.',
  Obligations: 'O que ainda falta pagar até o fim do mês, com os vencidos.',
  Consumption: 'Compras no cartão aparecem na data de vencimento da fatura, que é o mês em que elas contam.',
  ProjectedConsumption: 'Compras no cartão aparecem na data de vencimento da fatura, que é o mês em que elas contam.',
  EssentialSpending: 'Soma dos três últimos meses fechados. Dividida por três, é a média mensal.',
  IncomeCommitment: 'Parcelas de dívidas, despesas em categorias de financiamento ou empréstimo e parcelas de cartão do mês. A parcela do cartão conta no vencimento da fatura.',
}
