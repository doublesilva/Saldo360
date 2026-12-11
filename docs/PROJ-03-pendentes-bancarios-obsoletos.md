# Agendamentos bancários obsoletos

A sincronização consulta a Pluggy por conta e cursor. Um pendente bancário armazenado que ficou fora da listagem geral é consultado novamente pelo ID externo, sem recorte de datas. A ausência só vale quando esse lote termina, sem cursor restante, com IDs únicos e pertencentes à conta e ao lote. Falha, limitação ou resposta incompleta deixa o lote sem reconciliação de ausências. A próxima sincronização volta a verificar os pendentes existentes.

A ausência confirmada exclui o débito da projeção pela marcação lógica de ausência. Uma nova observação válida pode restaurar um pendente ausente. Um cancelamento explícito fica no histórico como `Cancelled`. O descarte manual na Visão Geral registra a decisão vinculada ao ID importado e exclui o agendamento das projeções mesmo se a Pluggy voltar a enviá-lo. Lançamentos efetivados e compromissos manuais são preservados. A reavaliação automática só pode retirar uma confirmação de valor que dependia de uma fonte invalidada.

A Visão Geral recarrega os resultados e a projeção após o descarte. O backend calcula as projeções com os dados atuais e as respostas de planejamento usam `no-store`.

O Pluggy documenta que a remoção de um agendamento cancelado pode aparecer na primeira sincronização após a data prevista. Antes disso, se o banco já confirmou o cancelamento, use o descarte do agendamento na Visão Geral. [Referência da Pluggy](https://v2.docs.pluggy.ai/en/docs/open-finance/considerations-faq)

## Pagamento de fatura agendado no banco

Um boleto ou débito agendado que paga uma fatura de cartão ainda estimada (sem total do banco) substitui a estimativa no saldo projetado: sai o valor agendado, na data do banco, uma vez só. Exemplo: a fatura de dezembro/2026 do cartão Nubank PJ estava estimada em R$ 1.738,71 e o Itaú PF já tinha agendado "Pagamento de boleto NU PAGAMENTOS SA" de R$ 1.421,57 para 14/12; antes, os dois eram somados.

A evidência é a própria história da conta (`CardBillScheduleMatcher`): a conta pagadora já pagou fatura **deste** cartão com um movimento de mesma descrição, e o agendamento cai a até 3 dias do vencimento. Só pares únicos nos dois sentidos: uma descrição usada para dois cartões com vencimentos próximos (ex.: "ITAU UNIBANCO HOLDING" para Credicard e Iti) ou dois agendamentos para uma fatura não decidem nada. Fatura com total do banco segue a regra geral de candidatos (valor a até 10%). Sem evidência, fatura e débito continuam separados. O cartão continua mostrando a própria estimativa; quando o boleto é efetivado, o reconhecimento normal do pagamento de fatura assume.

## Homologação de dezembro de 2026

Conferir o retorno da integração e o registro importado do Pix agendado para 14/12 na Itaú PF. A regra compara identificadores e estado do registro. Após a reconciliação, conferir os valores mantendo os demais lançamentos e premissas.

A cópia local contém uma observação de 31/10/2026 em escopo PF. O movimento consta como `Pending`, com contabilização `WaitingPosted`, sem alterações posteriores nem ausências registradas. Em 02/12/2026, a consulta autenticada à Pluggy percorreu as duas páginas da conta sem truncamento e encontrou o mesmo agendamento como `PENDING`, apesar do cancelamento no Itaú informado pelo titular. A próxima evidência automática depende do retorno do provedor. A homologação das projeções segue pendente.

| Indicador | Valor esperado |
| --- | ---: |
| Despesas fora dos cartões | R$ 3.187,84 |
| Consumo projetado PF | R$ 10.109,45 |
| Despesas Itaú PF | R$ 9.636,96 |
| Recuperação projetada do cheque especial | R$ 3.376,17 |
| Saldo projetado | -R$ 10.005,15 |
