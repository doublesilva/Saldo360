# FINUX-61: plano de saída do cheque especial

Responde "quanto preciso reduzir por mês para sair em N meses?" e acompanha o plano salvo. Fica em Planejamento → Cenários, com atalho em "Recuperação financeira" na Visão Geral.

## Cálculo

- **Base:** o saldo diário da FINUX-43, por 12 meses. Na conta PF principal com metas, gastando até as metas (`Targets`); nas demais, só o já conhecido (`Known`). A saída sem reduzir nada é a mesma da Visão Geral.
- **Início:** a redução começa no mês seguinte, porque o corrente já está em parte gasto.
- **Alívio com um mês de atraso:** a redução de um mês só melhora o saldo no 1º dia do seguinte. No cartão, o alívio chega no pagamento da fatura.
- **Redução:** o menor valor mensal, em reais inteiros, que mantém a conta fora do limite do primeiro ao último dia, do mês escolhido até o fim do horizonte.
- **Juros e IOF:** o que deixa de ser cobrado é a diferença entre os dois saldos, pela mesma regra da projeção (`ExtraUse`), e ajuda na saída. A economia exibida é a dos 12 meses. Sem a taxa da conta, fica "Indisponível".
- **Depois da saída:** se parar de reduzir faz a conta voltar ao limite, a tela avisa.

## Viabilidade

| Estado | Quando |
| --- | --- |
| Cabe no gasto livre | A redução é no máximo o que falta para as metas no mês mais apertado até a saída |
| Exige rever compromissos | Passa do gasto livre, mas não de todo o gasto do mês mais apertado |
| Inviável | Passa de todo o gasto previsto de algum mês até a saída; não pode ser salvo |

## Plano salvo

- Tabela `overdraft_exit_plans`: guarda redução, mês de saída, economia e o saldo combinado no fim de cada mês. Um plano ativo por conta; trocar ou encerrar mantém o anterior guardado.
- O servidor recalcula ao salvar. Se o valor mostrado já não for o da projeção, recusa (409) e nada é gravado.
- Acompanhamento: compara o uso do limite no fim de cada mês. O mês corrente mostra o uso de hoje e não é avaliado antes de terminar.
- O plano é meta: não cria lançamento, previsão nem altera orçamento.

## Limites conhecidos

- A diferença entre plano e realizado inclui receitas e outros gastos, não só a redução.
- "Inviável" usa todo o gasto previsto; uma redução possível nesse critério ainda pode ser difícil na prática.
- O horizonte é de 12 meses.

## API

`GET`, `POST` e `DELETE /api/financial-workspaces/{id}/monthly-plan/overdraft-exit-plan`. No `GET`, sem `accountId` vale a conta PF principal.
