# Agendamentos bancários obsoletos

A sincronização consulta a Pluggy por conta e cursor. Um pendente bancário armazenado que ficou fora da listagem geral é consultado novamente pelo ID externo, sem recorte de datas. A ausência só vale quando esse lote termina, sem cursor restante, com IDs únicos e pertencentes à conta e ao lote. Falha, limitação ou resposta incompleta deixa o lote sem reconciliação de ausências. A próxima sincronização volta a verificar os pendentes existentes.

A ausência confirmada exclui o débito da projeção pela marcação lógica de ausência. Uma nova observação válida pode restaurar um pendente ausente. Um cancelamento explícito fica no histórico como `Cancelled`. O descarte manual na Visão Geral registra a decisão vinculada ao ID importado e exclui o agendamento das projeções mesmo se a Pluggy voltar a enviá-lo. Lançamentos efetivados e compromissos manuais são preservados. A reavaliação automática só pode retirar uma confirmação de valor que dependia de uma fonte invalidada.

A Visão Geral recarrega os resultados e a projeção após o descarte. O backend calcula as projeções com os dados atuais e as respostas de planejamento usam `no-store`.

O Pluggy documenta que a remoção de um agendamento cancelado pode aparecer na primeira sincronização após a data prevista. Antes disso, se o banco já confirmou o cancelamento, use o descarte do agendamento na Visão Geral. [Referência da Pluggy](https://v2.docs.pluggy.ai/en/docs/open-finance/considerations-faq)

## Pagamento de fatura agendado no banco

Um boleto ou débito agendado que paga uma fatura de cartão ainda estimada (sem total do banco) substitui a estimativa no saldo projetado: sai o valor agendado, na data do banco, uma vez só. Exemplo: a fatura de dezembro/2026 do cartão Nubank PJ estava estimada em R$ 1.738,71 e o Itaú PF já tinha agendado "Pagamento de boleto NU PAGAMENTOS SA" de R$ 1.421,57 para 14/12; antes, os dois eram somados.

A evidência é a própria história da conta (`CardBillScheduleMatcher`): a conta pagadora já pagou fatura **deste** cartão com um movimento de mesma descrição, e o agendamento cai a até 3 dias do vencimento. Só pares únicos nos dois sentidos: uma descrição usada para dois cartões com vencimentos próximos (ex.: "ITAU UNIBANCO HOLDING" para Credicard e Iti) ou dois agendamentos para uma fatura não decidem nada. Fatura com total do banco só aceita o agendamento do valor exato a pagar (ex.: Personnalité, R$ 7.389,30 em 15/12/2026 por "Débito automático FATURA PERSON MULT BLACK"); um valor diferente pode ser pagamento parcial ou mínimo e segue como candidato ambíguo. A comparação usa só a descrição principal do banco: a descrição bruta às vezes chega cortada ("...Mult Bla"). Sem evidência, fatura e débito continuam separados. O cartão continua mostrando a própria estimativa; quando o boleto é efetivado, o reconhecimento normal do pagamento de fatura assume.

## Débito pendente de fatura que outra conta já pagou

Quando a instituição para de atualizar a conta, um débito que estava pendente nunca é efetivado nem some da leitura, e descontaria do saldo projetado para sempre. O débito fica fora da projeção (`CardBillScheduleMatcher.AlreadyPaid`) quando toda a evidência existe: a conta já pagou fatura **deste** cartão com a mesma descrição, o valor é exatamente o total que o banco informou para a fatura, a data cai a até 3 dias do vencimento, essa fatura já está paga por inteiro por outro movimento e a data do débito passou há mais de 3 dias (antes disso ele ainda pode estar em processamento). Falta qualquer uma, o débito continua contando. Nada é gravado: o registro importado não muda e, se o banco efetivar o débito depois, ele entra como movimento realizado. Caso de origem: débito "BUSINESS" de R$ 195,00, de 16/11/2026, na conta Itaú PJ, com a fatura quitada em 13/11 pela conta Nubank PJ; o saldo projetado do consolidado PF/PJ em dezembro ficava R$ 195,00 menor.

## Vencido com débito já agendado no banco

Uma despesa prevista que venceu, mas cujo débito o banco já lista como pendente (par seguro ou vínculo da regra de cobertura), não está atrasada (`PendingBankCoverage.ScheduledOverdue`): com data de hoje em diante, o dinheiro sai na data do banco; com data passada, o pagamento está em processamento. O saldo projetado lança o valor da obrigação na data do banco (ou hoje, se em processamento), uma vez só; a Agenda mantém a data de vencimento, mostra "Agendado no banco para DD/MM" ou "Em processamento no banco desde DD/MM" em vez de "Vencido" e tira o valor de "Despesas vencidas"; a Visão Geral lista o compromisso entre os próximos, na data do banco, e ele sai do alerta de vencidos. Caso de origem: em 11/12/2026, CEEE (R$ 139,71, agendada para 15/12), Vivo (R$ 361,00, 17/12) e ASTTI (R$ 140,00, boleto em processamento desde 10/12) somavam R$ 640,71 "vencidos". Quando o banco deixa de listar o débito como pendente sem efetivá-lo (cancelado), a obrigação volta a ser vencida. Débito ambíguo nunca tira uma obrigação dos vencidos.

A decisão não depende da data final consultada. Os agendamentos são lidos por inteiro, inclusive os de depois do período, para saber quando cada compromisso sai; no saldo entram só os valores do período. Um compromisso que vence no período e foi agendado para depois dele não desconta no período e permanece na leitura com a data do banco (Plano × Realizado continua mostrando o que ficou em aberto de meses anteriores). A mesma regra vale para fatura de cartão agendada e para a Agenda de um mês já encerrado. Um débito no fim do período também enxerga parcelas e transferências previstas dos dias seguintes (até `PendingBankCoverage.CandidateDays`) que ele pode estar pagando. Caso de origem: em 15/12/2026, a Vivo (R$ 361,00, vencida em 10/12, agendada para 17/12) saía hoje quando a consulta terminava em 15 ou 16/12, e o saldo do dia 15 mudava de −R$ 9.748,65 para −R$ 10.109,65.

## Homologação de dezembro de 2026

Conferir o retorno da integração e o registro importado do Pix agendado para 14/12 na Itaú PF. A regra compara identificadores e estado do registro. Após a reconciliação, conferir os valores mantendo os demais lançamentos e premissas.

A cópia local contém uma observação de 31/10/2026 em escopo PF. O movimento consta como `Pending`, com contabilização `WaitingPosted`, sem alterações posteriores nem ausências registradas. Em 02/12/2026, a consulta autenticada à Pluggy percorreu as duas páginas da conta sem truncamento e encontrou o mesmo agendamento como `PENDING`, apesar do cancelamento no Itaú informado pelo titular. A próxima evidência automática depende do retorno do provedor.

Conferido em produção em 16/12/2026: o agendamento foi descartado pelo usuário em 02/12 e, depois da data prevista, a Pluggy deixou de listá-lo (seis sincronizações seguidas), sem débito efetivado correspondente. Ele está fora das projeções. Os valores da tabela abaixo são os esperados em 02/12 e não foram recalculados, porque os lançamentos do mês mudaram desde então.

| Indicador | Valor esperado |
| --- | ---: |
| Despesas fora dos cartões | R$ 3.187,84 |
| Consumo projetado PF | R$ 10.109,45 |
| Despesas Itaú PF | R$ 9.636,96 |
| Recuperação projetada do cheque especial | R$ 3.376,17 |
| Saldo projetado | -R$ 10.005,15 |
