import type { PlanningTabKey, RouteSection } from './routing'

export const pageHelp: Record<RouteSection, string> = {
  overview: 'Compare o consumo do orçamento, o resultado de caixa e o saldo bancário projetado. O consumo realizado inclui compras no cartão. Abra os detalhes de cada bloco para conferir a composição, a cobertura e a origem dos dados.',
  calendar: 'Consulte o realizado e os próximos compromissos por data. As compras de cartão entram no orçamento. O caixa projetado inclui uma saída por fatura no vencimento.',
  transactions: 'Consulte receitas, despesas e compromissos realizados ou previstos. Use os filtros para separar conta, competência e tipo.',
  accounts: 'A projeção inclui previsões pendentes vencidas e as que vencem até a data escolhida. Transferências próprias movimentam as duas contas e mantêm o saldo consolidado.',
  cards: 'Consulte compras, faturas, pagamentos e limite disponível por cartão. Uma compra pode comprometer o limite antes de entrar na fatura do mês.',
  transfers: 'Registre movimentações já realizadas entre suas contas. A transferência reduz o saldo da origem e aumenta o do destino pelo mesmo valor. Para corrigir, cancele e registre de novo.',
  planning: 'Planeje receitas, despesas e transferências do mês e consulte as metas definidas no Orçamento. O planejamento não cria lançamentos, pagamentos ou transferências.',
  budgets: 'Compare os limites das metas com o consumo e o valor disponível. Você pode definir limites para despesas fixas, cartões ou categorias.',
  goals: 'Acompanhe quanto já foi reservado para cada objetivo. O valor alocado permanece dentro do saldo realizado da conta. Na aba Patrimônio, veja o que você tem menos o que deve, com a data e a origem de cada valor, e quanto das despesas essenciais é pago sem o seu trabalho.',
  planned: 'Previsões pendentes ficam fora do saldo realizado, inclusive as vencidas. Use Realizar para registrar o valor e a data efetivos e atualizar o saldo.',
  recurrences: 'Cadastre compromissos repetitivos e consulte suas ocorrências. Use a materialização para transformar as ocorrências em previsões.',
  debts: 'Acompanhe o principal, as parcelas e os pagamentos de dívidas e financiamentos.',
  categories: 'Organize receitas e despesas em categorias e subcategorias usadas nos lançamentos e no orçamento.',
  settings: 'Defina aqui os valores que entram nas projeções: cheque especial, provisão, receita PJ e dias úteis. O orçamento pessoal é privado. Participar de uma família não compartilha seus dados financeiros nem muda o orçamento ativo.',
  automation: 'Acompanhe conexões bancárias, sincronizações e revisão de categorias. Abrir a central não inicia uma execução.',
}

/** No menu por pergunta (FINUX-52), cada aba do Planejamento aparece como tela própria: a ajuda fala da aba aberta. */
export const planningHelp: Record<PlanningTabKey, string> = {
  monthly: pageHelp.planning,
  projection: 'Veja o saldo de cada mês, o risco e o uso do cheque especial, só com o que já é conhecido ou, na conta pessoal, gastando até as metas. A projeção não cria lançamentos.',
  scenarios: 'Veja quanto reduzir por mês para sair do cheque especial, salve o plano e acompanhe. Monte também simulações manuais e compare com o plano. Simular não cria lançamentos nem altera valores reais.',
}
