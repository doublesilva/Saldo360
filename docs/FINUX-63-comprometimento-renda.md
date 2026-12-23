# FINUX-63: comprometimento da renda

Implementa a FINUX-40. Aparece em Visão Geral › Saúde financeira › Comprometimento da renda, para o mês e a conta escolhidos.

**Percentual = comprometido no mês ÷ renda recorrente mensal**, com uma casa. Pode passar de 100%.

## O que conta como comprometido

| Parte | O que entra | Quando conta |
| --- | --- | --- |
| Dívidas | Pagamentos e saldo das parcelas de dívidas cadastradas | Data do pagamento ou vencimento |
| Financiamentos | Despesas pagas ou previstas em categorias cujo nome (ou o da principal) tenha "financiamento", "empréstimo", "consórcio", "crediário" ou "dívida" | Data da despesa |
| Parcelas de cartão | Compras com mais de uma parcela, inclusive financiamento de fatura e as que o banco devolve uma a uma (vale o total de parcelas que ele informa) | Vencimento da fatura |

Compras à vista, contas da casa, juros do cheque especial e provisões de gasto ficam fora.

A mesma parcela não entra duas vezes:

- os itens são os fatos do orçamento, em que cada obrigação tem uma única origem (o pagamento da fatura não é um fato);
- cada fato entra em uma só parte, nesta ordem: dívida, parcela de cartão, financiamento;
- das parcelas ainda não faturadas, só entram as que o motor de cartões não encontrou em nenhuma fatura.

## O que conta como renda recorrente

A janela são os três meses fechados antes de hoje; num mês passado, os três anteriores a ele. Só conta a origem que recebeu em **cada um** dos três meses, pela mediana dos três:

- **Recebimentos da PJ:** a soma das contas PJ, porque o nome do pagador muda quando a conta muda. Valor antes dos impostos.
- **Repasse da PJ:** só com uma conta PF escolhida. No conjunto das contas ele é interno e não conta de novo.
- **Outras receitas:** por pagador.

Rendimentos, estornos, devoluções, reembolsos e categorias fora das receitas não contam. Recorrência cadastrada sem recebimento também não: falta a evidência.

## Quando falta base

| Código | Efeito |
| --- | --- |
| `InsufficientHistory` | Indisponível: algum dos três meses não tem receita |
| `NoRecurringIncome` | Indisponível: nenhuma origem se repetiu nos três meses |
| `VariableIncome` | Ressalva: o menor mês da renda é menos da metade do maior |
| `UnassignedCommitments` | Ressalva: numa conta só, há parcela sem conta de pagamento, que ficou fora |
| `CardInstallmentsIncomplete` | Ressalva: há parcelas de cartão que ainda não podem ser previstas |
| `ReadFailed` | Indisponível: a leitura falhou |

Indisponível nunca vira zero, e o valor comprometido continua visível.

## Contrato

`incomeCommitment` (campo novo ao final de `financial-dashboard/overview`) traz percentual, partes, renda, origens e motivos. "Ver itens" usa `composition-items?code=IncomeCommitment`, e o servidor confere a soma com o valor mostrado. Sem migração e sem gravação.

## Limites conhecidos

- O financiamento é reconhecido pelo nome da categoria. "Aluguel e financiamento" entra inteira, mesmo quando a despesa é aluguel; um financiamento em outra categoria fica fora até ser recategorizado.
- Pix parcelado no cartão conta pela parcela inteira. Se a própria despesa do Pix estiver numa categoria de financiamento, ela também conta no mês em que foi feita.
