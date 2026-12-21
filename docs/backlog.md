# Backlog

Registro curto. Cada item traz o motivo, o que foi observado no código e a proposta mínima; o que já foi entregue fica marcado no próprio item. Na tabela FINUX, a coluna Situação resume o estado: Entregue, Parcial (o que falta está no escopo ou nas seções de entrega), Medido, Não iniciado. Nada aqui altera saldos realizados.

## 1. Padronização semântica de receitas e estornos entre telas

**Divergência observada (OBSERVADO no código, 2026-10-31).**

| Tela / endpoint | Como calcula "entradas" e "receitas" | Devolução bancária (origem `PluggyRefund`) |
| --- | --- | --- |
| Contas — `GET /accounts/flows`, `GET /accounts/{id}/balance` (`SumMovementsAsync`) | `income` = todo lançamento do tipo receita não cancelado; `expense` = todo do tipo despesa | entra em `income` (conceito de caixa/saldo) |
| Visão Geral — "Receitas do mês" e "Despesas do mês" (`FinancialTransactionKpi`) | Receita econômica e consumo líquido | fora das receitas; abate a despesa (consumo) |
| Agenda — resumo (`realizedIncome`, `realizedExpense`, `realizedRefunds`) | Mesma regra da Visão Geral (`FinancialTransactionKpi`) | fora das receitas, abate a despesa, e é informada à parte em `realizedRefunds` |
| Orçamento / metas | Consumo líquido (fatos de orçamento): a devolução é um fato negativo na categoria e na natureza da despesa devolvida | abate o consumo no mês do crédito |
| Lançamentos | Lista bruta (a devolução é um lançamento `Income` com `origin=PluggyRefund`) | aparece como crédito identificado ("Devolução (não é receita)") |
| Visão Geral — bloco "Entradas e saídas do mês" | **Caixa** (corrigido em 2026-10-31): total de entradas = todos os créditos efetivos da conta + transferências recebidas; total de saídas = todos os débitos efetivos + transferências enviadas; devoluções e transferências sempre à parte | devolução em "Devoluções e estornos", fora de "Receitas de fontes externas" |

**Conclusão.** Os saldos e os totais de CAIXA não divergem (o saldo soma o crédito da devolução uma vez). A divergência é de CLASSIFICAÇÃO: a tela Contas chama de `income` o que a Visão Geral e a Agenda separam em receita × devolução. Havia uma divergência de total de caixa no bloco "Entradas e saídas do mês" (usava os indicadores líquidos); foi corrigida e coberta por teste (`RefundsAreCashCreditsInTheOverviewTotals…`).

**Proposta mínima (não implementada).** Em `GET /accounts/flows` expor `refunds` por conta (aditivo) e tornar `income` = receitas sem devolução, de modo que `totalInflows = income + refunds + transfersReceived` e `totalOutflows = expense (bruta) + transfersSent`, com a mesma consulta `FinancialTransactionKpi` das outras telas. Regra de nomenclatura: estorno e devolução nunca são "receita econômica"; entram em entradas de caixa.

**Implementado** no commit `2d67a68` (feat(accounts): separar devolução de receita nas entradas de caixa de Contas): `accounts/flows` expõe `refunds`, `nonRevenue` e `revenue` (aditivos) e a tela Contas mostra receitas e devoluções separadas. O contrato de `income` foi mantido (continua incluindo a devolução).

## 2. Backlog atualizado: pendentes de decisão × ignoradas

O aviso "N movimentações aguardam revisão" conta `NeedsReview` e também `Ignored` (decisão "Não contabilizar" ou lançamento cancelado, exceto os anteriores ao início da importação). A fila "Movimentos para revisar" lista só o que depende de decisão. Proposta: expor em `coverage` (aditivo) `pendingDecisionCount` e `ignoredByUserCount`, sem mudar `reviewCount`, que é compartilhado com a conciliação de saldo; e ajustar o texto do aviso para citar as duas contagens.

**Implementado** com a conciliação do conjunto (FINUX-06, commit `253cd9e`): `coverage` expõe `pendingDecisionCount`, `ignoredByUserCount` e `pendingDecisionInMonth`, o motivo `MovementsIgnoredByUser` separa o que o usuário ignorou, e o aviso da Visão Geral cita o que aguarda decisão.

## 3. Seletor de agrupamento PF/PJ

O seletor da Visão Geral só tem "principal", "todas" e uma conta. `TransferPerspective` já aceita qualquer conjunto de contas; falta expor perspectivas "só PF" e "só PJ" (conjuntos por `FinancialScope`) no plano e no overview, com a mesma regra: transferência entre contas do conjunto é neutralizada; a que cruza a fronteira é entrada ou saída.

**Adiado (17/12/2026).** Em produção há uma conta ativa em cada escopo (PF e PJ), então "só PF" e "só PJ" mostrariam o mesmo que escolher a conta. Retomar quando houver mais de uma conta ativa num escopo: a mudança atinge todas as leituras que hoje aceitam uma conta ou todas.

## 4. Natureza de pró-labore e distribuição de lucros

Não existe no modelo (verificado). Quando for criada, deve ser uma natureza/finalidade do lançamento bancário já existente, sem segunda contabilização, sem classificação fiscal e sem confundir entrada de caixa com faturamento. Não implementar antes da decisão de produto.

## 5. Transferências previstas

Em produção: previsão avulsa entre contas próprias, projeção nas duas pontas, Agenda, associação com a transferência realizada e itens da composição do fluxo de caixa (ver `docs/T16-transferencias-previstas.md`). Restam extras de baixa prioridade: previsão recorrente de transferência (hoje o repasse PJ → PF é projetado automaticamente) e linhas de planejamento de transferência que gerem previsão.

## FINUX — Financial Intelligence & User Experience

Revisão de 28/11/2026. A documentação histórica registra entregas de fundação, autenticação, família e movimentações (T01–T05), agenda e projeção (T06), planejamento de seis meses (T07), cartões (T09), recorrências (T11), cenários e recuperação (T12) e objetivos (T14). Dívidas e financiamentos (T13) têm implementação parcial segundo a avaliação. Pluggy, projeções PF/PJ e conciliação seguem em refinamento. O histórico local inclui débitos pendentes na Agenda (6387bee) e automações para pagamento de fatura (2eb74e8) e IPTU (3fa13f3). A avaliação tem cobertura parcial e não estima percentual de conclusão.

P0 cobre confiabilidade financeira e precede a liberação dos novos indicadores. P1 cobre arquitetura da informação, mobile e saúde. P2 cobre simulações, automação proativa e PWA. P3 cobre evolução patrimonial. Os vínculos abaixo reaproveitam entregas e itens abertos. As tarefas registram o trabalho residual de cada frente e não indicam homologação.

| ID | Tarefa | Prioridade | Situação | Referência ou escopo |
| --- | --- | --- | --- | --- |
| FINUX-01 | Auditoria integral das projeções PF/PJ | P0 | Entregue, homologado em 19/12/2026 | Reproduzir divergências de dezembro e confirmar a classificação da conta Nubank PJ com evidência. |
| FINUX-02 | Unificar os motores de cálculo da Visão Geral | P0 | Regras repetidas unificadas (em produção) e FINUX-44, 45 e 48 em produção em 20/12/2026 (`5c19ba4`); ver "FINUX-02" abaixo | Reutilizar T10.1 e PROJ-01. Comparar eventos, escopos e snapshots antes de consolidar. |
| FINUX-03 | Validar recebimentos PJ por competência trabalhada | P0 | Entregue, homologado em 19/12/2026 | PROJ-06 e 883485f cobrem a previsão. Validar regressão de novembro trabalhado com pagamento em dezembro. |
| FINUX-04 | Validar reserva tributária sobre recebimentos efetivos do mês anterior | P0 | Entregue, homologado em 16/12/2026 | 24f1647 registra validação local no histórico. Reproduzir o valor zerado observado e verificar cobertura da tela. |
| FINUX-05 | Integrar repasses automáticos ao motor de projeção | P0 | Entregue, homologado em 16/12/2026 | Consolidar com PROJ-06 e item 5. Verificar inclusão nas projeções individuais e neutralização no consolidado. |
| FINUX-06 | Eliminar diferenças de saldo não explicadas | P0 | Entregue, homologado em 16/12/2026 | Amarrar conciliação, caixa e cheque especial à auditoria 01. Documentar diferenças legítimas de escopo ou referência. |
| FINUX-07 | Criar contrato unificado de qualidade financeira | P0 | Em produção e conferido em 20/12/2026 (issue #44) | Cada bloco e cada mês informam só a cobertura que os afeta: um cartão com dado parcial não marca mais os meses que não dependem dele, e fatura paga por outra conta não deixa parcial a visão de uma conta só. Os motivos saem de um dicionário único no cliente (`dataQualityText.ts`), com causa e efeito no valor, e aparecem pelos componentes de dado parcial e indisponível; um teste de contrato exige texto para todo motivo de cobertura do servidor. Limite conhecido: lançamento de cartão em revisão ainda não é separado por mês. |
| FINUX-08 | Definir nova arquitetura da informação | P1 | Entregue | Partir de R01 e da navegação móvel agrupada. Organizar Entender, Decidir e Investigar. |
| FINUX-09 | Criar design system financeiro | P1 | Entregue na Visão Geral | Aplicado à Visão Geral. O componente de valores preserva centavos e distingue zero de indisponível. Estados e gravidade têm rótulo textual, e controles têm foco visível. |
| FINUX-10 | Redesenhar dashboard desktop | P1 | Entregue | Resumo e próximas ações dividem a primeira faixa em telas largas. Diagnóstico, composição e cheque especial ficam sob demanda. O mobile mantém leitura em uma coluna. |
| FINUX-11 | Implementar dashboard mobile dedicado | P1 | Entregue (evoluído em FINUX-35) | Compartilhar o contrato do desktop e validar consulta rápida. |
| FINUX-12 | Implementar navegação inferior mobile | P1 | Entregue | Aplicar os cinco destinos definidos em 08. |
| FINUX-13 | Criar central de saúde financeira | P1 | Parcial: cobertura de despesas essenciais depende de FINUX-39 | Cobrir as cinco dimensões e sinalizar dados insuficientes. |
| FINUX-14 | Calcular disponibilidade segura para gastos | P1 | Entregue | Considerar saldo próprio, compromissos e cobertura dos dados. |
| FINUX-15 | Centralizar projeção de recuperação do cheque especial | P1 | Entregue | Reusar T10.4 e apresentar data, premissas e trajetória no contrato comum. |
| FINUX-16 | Criar previsão de risco de insuficiência financeira | P1 | Entregue | Usar menor saldo projetado e compromissos da Agenda. |
| FINUX-17 | Implementar detalhamento rastreável dos indicadores | P1 | Parcial: composição do caixa e orçamento; faltam os demais indicadores | Expor composição, origem, referência e escopo sob demanda. |
| FINUX-18 | Simulador de compras e parcelamentos | P2 | Entregue | Reusar cenários e projeção de cartões. Demonstrar impacto em orçamento, caixa e recuperação. |
| FINUX-19 | Simulador de redução de despesas | P2 | Entregue | Reusar cenários para comparar impacto com a projeção base. |
| FINUX-20 | Simulador de renegociação de dívidas | P2 | Entregue | Partir de T13 e explicitar premissas, encargos e fluxo. |
| FINUX-21 | Comparação entre planejamento e realização | P2 | Entregue | Evoluir T10.1 e T10.2 usando as mesmas bases. Integrar a distinção de caixa e consumo do item 1. |
| FINUX-22 | Recomendações financeiras contextualizadas | P2 | Entregue | Mostrar causa, impacto e alternativas sustentadas pelos dados. |
| FINUX-23 | Resumo financeiro automático via Telegram | P2 | Não iniciado (só a especificação) | Plano de consentimento, segurança e entrega documentado. [Especificação](FINUX-23-resumo-telegram.md). |
| FINUX-24 | Otimizar experiência PWA e instalação mobile | P2 | Parcial: falta instalar em aparelho real | Verificar instalação e desempenho em condições representativas. |
| FINUX-25 | Evolução do patrimônio líquido | P3 | Parcial: nada é salvo | Definir cobertura de ativos, passivos e referências de avaliação. |
| FINUX-26 | Planejamento de reserva de emergência | P3 | Parcial: nada é salvo | Evoluir os objetivos de T14 para cobertura de despesas essenciais. |
| FINUX-27 | Indicadores de liberdade financeira | P3 | Parcial: nada é salvo | Definir premissas e critérios com base em patrimônio, reserva e fluxo. |
| FINUX-28 | Padronizar a identidade visual | P1 | Entregue; falta conferir no OAuth e em aparelho real | Usar a carteira branca com barras verdes sobre fundo azul de `Saldo360_OAuth_120x120.png` como referência. Versionar a marca e conferir legibilidade no cabeçalho, na barra lateral, no login e no favicon. Validar o recorte no consentimento OAuth quando aplicável e coordenar os ícones instaláveis com FINUX-24. |
| FINUX-29 | Consolidar tokens e tipografia | P1 | Entregue | Mapear as variáveis de `index.css`, `AppShell.css` e `Overview.css` para tokens semânticos compartilhados de superfície, texto, borda, foco, ação e estados. Definir escalas de espaçamento, raios e tipografia com números tabulares. Validar contraste nos temas em uso. Depende de FINUX-28. |
| FINUX-30 | Padronizar os componentes financeiros | P1 | Entregue | Reutilizar e documentar cartão de indicador, valor monetário, seletor de competência e escopo, alerta, gráfico e lista. Demonstrar carregamento, vazio, erro, dado parcial e indisponível. Exibir BRL com precisão de centavos no detalhe, distinguir zero de indisponível e identificar saldo próprio, limite, realizado e projetado com texto. Depende de FINUX-29. |
| FINUX-31 | Documentar a composição responsiva e aplicá-la à Visão Geral | P1 | Entregue | Vincular FINUX-08 e FINUX-10 a FINUX-12. No desktop, colocar resumo e próximas ações na primeira faixa, com análise e composição abaixo. No mobile, manter competência e escopo no topo, indicador principal acima da dobra, até quatro indicadores e dois alertas iniciais, navegação inferior e detalhes sob demanda. Depende de FINUX-29 e FINUX-30. |
| FINUX-32 | Homologar layout, acessibilidade e leitura financeira | P1 | Parcial: D9, D10, compreensão em 10 s, zoom de 200% e leitor de tela | Registrar capturas com dados sintéticos em 360×800, 390×844, 768×1024, 1440×900 e 1920×1080. Verificar ausência de rolagem horizontal, leitura de valores longos e negativos, foco, teclado, leitor de tela, contraste e estados com rótulo (WCAG 2.2 AA). Medir compreensão da saúde em até 10 segundos e acesso ao Plano mensal em até duas interações. Conferir os mesmos valores por competência e escopo nos dois layouts. Depende de FINUX-31. |
| FINUX-33 | Estender o padrão às telas financeiras | P2 | Parcial: faltam as demais telas | Após FINUX-32, migrar Agenda e Movimentações, depois Planejamento e Orçamento. Reusar componentes, preservar rotas, filtros e os contratos da API e validar a rastreabilidade do indicador ao lançamento com FINUX-17. |
| FINUX-34 | Veredito de saúde financeira calculado no backend | P1 | Entregue | Expor no contrato da Visão Geral um estado único (coberto, depende de crédito, insuficiência projetada, dados insuficientes), uma frase de resposta, a causa principal, a data crítica e a qualidade do dado. Reusar a cobertura da decisão, a recuperação do cheque especial e o contrato de qualidade. O frontend apenas apresenta. Depende de FINUX-07. **Implementado (17/12/2026):** `decision.verdict` (aditivo) com estado, causa (saldo próprio, usa o cheque especial, passa do limite, depende da receita estimada ou o motivo da indisponibilidade), data crítica, déficit, conta (no consolidado, a pior), o caminho sem receitas estimadas quando ele piora, saída prevista do cheque especial e qualidade (confirmado, preliminar, indisponível). Próximas ações e Saúde financeira só traduzem os códigos. Motivo, em produção: em janeiro a conta PF só fica dentro do limite com a receita PJ estimada, e a tela não dizia isso. |
| FINUX-35 | Visão mobile dedicada "Hoje" | P1 | Entregue; faltam telas de investigação próprias | Tela executiva de cerca de uma altura de tela: competência e escopo, veredito, disponibilidade segura, menor saldo projetado com data, cheque especial atual → fechamento → saída prevista, até duas ações e atalhos para Agenda, Orçamento e simulação. Detalhes em telas de investigação, não em rolagem. Mesmo domínio e API do desktop, que continua analítico. Medir com FINUX-32: veredito acima da dobra e compreensão em até 10 segundos. Depende de FINUX-34 e FINUX-36. **Implementado (17/12/2026):** no celular a Visão Geral abre com o bloco "Hoje" (veredito e qualidade, menor saldo previsto com data, cheque especial hoje → fechamento → saída prevista ou saldo hoje → fechamento, disponibilidade segura ou o motivo de não ter valor, atalhos para Agenda, Orçamento e Simular) e as próximas ações sem repetir o veredito; o resto fica recolhido em "Análise do mês". Antes, a página tinha 4,6 telas em 390×844 e o veredito só aparecia recolhido no fim. Sem mudança no servidor nem no desktop. **Revisto (em produção em 19/12/2026, `a6cb27a`, conferido no celular):** a análise do mês voltou a ser a visão padrão do celular e o "Hoje" virou uma linha recolhida com o veredito. Aberto, mostra o menor saldo com a data, o uso do cheque especial hoje e no fechamento, juros e IOF, os dois cenários de saída, a disponibilidade e os atalhos. As próximas ações vêm logo após o resumo e voltam a avisar sobre cobertura e cheque especial. Pendente: levar cada detalhe a telas de investigação próprias e medir com FINUX-32 (compreensão em até 10 segundos, zoom de 200%). |
| FINUX-36 | Procedência compacta dos indicadores | P1 | Entregue | Substituir as linhas de origem repetidas por card por um selo único de atualização no topo. Exibir origem e horário por indicador apenas quando o dado estiver atrasado, parcial ou indisponível, mantendo o detalhe sob demanda (FINUX-17). **Implementado (17/12/2026):** selo único no cabeçalho e linhas de origem só nos blocos recolhidos (d64b3ff e 497d780, 15/12). Em 17/12 o selo passou a mostrar o horário das contas do recorte exibido (a mais antiga, no consolidado) em vez da conexão sincronizada por último, e as datas e horas passaram a usar o dia de Brasília também entre 21h e 23h59. |
| FINUX-37 | Custo projetado do cheque especial | P1 | Entregue | Estimar os juros do mês pelo uso diário projetado e pela taxa informada pelo usuário, com premissas explícitas. Sem taxa informada, manter o estado não estimável atual. Mostrar no veredito e na recuperação (FINUX-15). **Implementado (18/12/2026):** os juros e o IOF já entravam estimados no saldo projetado; agora `decision.overdraftCost` (aditivo) informa o custo da competência pelo mês do débito, separado em já debitado, por debitar com valor conhecido e estimado, com a data do próximo débito. O débito real continua contando como custo depois que substitui a estimativa. Aparece no bloco "Hoje", na explicação do veredito, na Saúde financeira e no card do cheque especial; a Recuperação financeira mostra os encargos estimados até o mês da saída (`accumulatedOverdraftCharges` na projeção mensal). O aviso de encargo sem estimativa só aparece quando uma conta no cheque especial não tem a taxa cadastrada (antes aparecia sempre). Nenhum saldo ou projeção muda. Limites: o mês encerrado não mostra custo e os dias sem juros do banco não são considerados. |
| FINUX-38 | Medir desempenho da Visão Geral com dados reais | P1 | Parcial: medido; compressão, consulta repetida e seis meses depois da Visão Geral e deslocamento do "Hoje" em produção (18/12/2026); aquecimento do servidor em produção (18/12/2026); marcação das conexões fora das leituras em produção (18/12/2026); reaproveitamento de leituras no servidor e seis meses em leitura única em produção (19/12/2026); sessão e orçamento pedidos junto com a página implementados (19/12/2026), fora de produção; falta a primeira abertura depois de um deploy no celular | Medir p95 da resposta e LCP mobile p75 contra as metas da memória dos agentes antes de decidir por um contrato resumido para o mobile. Registrar quantas requisições a tela faz e evitar N+1. **Medido (18/12/2026):** ver [Desempenho da Visão Geral](#desempenho-da-visão-geral-finux-38). |
| FINUX-39 | Marcação de despesa essencial | P2 | Não iniciado | Natureza "Fixa" não equivale a essencial. Permitir marcar categorias essenciais para calcular a cobertura de despesas essenciais (FINUX-13) e a reserva de emergência (FINUX-26), hoje indisponíveis. |
| FINUX-40 | Comprometimento da renda | P2 | Não iniciado | Calcular a parcela da renda recorrente comprometida com dívidas, financiamentos e parcelas de cartão, por competência e escopo, sinalizando base insuficiente. |

### Revisão do roadmap de 10/12/2026

Avaliação conjunta das perspectivas de UX, arquitetura .NET e análise financeira ([memória dos agentes](AGENT-MEMORY.md)), feita sobre o código de `b4e16f9`, este backlog e as [capturas sintéticas de FINUX-32](finux-capturas/RELATORIO.md). A tela em produção não foi inspecionada nesta revisão.

- **Sequência.** Os indicadores P1 e P2 foram liberados antes da homologação P0 com dados reais (FINUX-01, 03 a 06 e issues #8 a #11). Em 16/12/2026 foram homologados FINUX-04, 05 e 06 e, em 19/12/2026, FINUX-01 e 03. Em 20/12/2026, FINUX-02 e a issue #11. No mesmo dia, FINUX-07 (issue #44), o último item P0; a projeção com cobertura parcial segue identificada como preliminar.
- **FINUX-02, um cálculo por fato (em produção em 20/12/2026, `6080df0`; 30 leituras de dez/2026 a fev/2027 comparadas antes e depois, sem mudança de valor).** Saldo e projeção já saíam do mesmo motor (Agenda → projeção mensal). O inventário achou regras reescritas fora dele:
  - *Divergiam e foram corrigidas.* Limite do cheque especial: só o Plano × Realizado usava o limite informado pelo banco; agora todas as telas usam o cadastrado e, sem ele, o do banco (zero do banco não vale como limite). Tributos a pagar da PJ: um imposto quitado antes do vencimento, ou com valor confirmado na recorrência, contava duas vezes e reduzia o repasse projetado. Juros previstos: o custo do mês ignorava o valor confirmado que o saldo usa. Conta PF do repasse: sem conta principal, o repasse podia ir para uma conta e o plano mostrar outra. Conta vencida no mês anterior com débito já no banco: o saldo a descontava no mês certo, mas a lista de itens não a mostrava.
  - *Só repetiam a fórmula e foram centralizadas.* Limite usado, disponível e excedido (`OverdraftUse`), data em que o débito do banco sai (`PendingBankCoverage.LeavesOn`) e atingimento da meta de recuperação. As somas da tabela de cenários saíram do navegador.
  - *Ficam separadas, com motivo.* Saldo realizado em Contas (soma direta no banco de dados) e saldo diário da Agenda (dia a dia) usam a mesma regra de receita e despesa e foram homologados sem diferença; a igualdade passa a ser verificada em FINUX-48. No navegador restam diferenças exatas entre dois valores prontos do servidor (ainda previsto, receitas próprias, confirmado − projetado), a soma da seleção em lote, o simulador local e as proporções dos gráficos: são apresentação, sem regra financeira. Os nomes de período (passado, atual, futuro) variam por contrato, com o mesmo corte de datas.
  - *FINUX-45, metas só no Orçamento (decisão D1; em produção em 20/12/2026, `5c19ba4`).* O Plano mensal consulta as mesmas metas e o mesmo consumo, com a parcela de conta e de cartão à vista e colunas que somam o projetado. Sem base planejada completa não há percentual nem diferença, e o motivo aparece.
  - *FINUX-44, situação vinda do servidor (em produção em 20/12/2026, `5c19ba4`).* Previsões usa a regra da Agenda: vencida com o débito já no banco deixa de ser "Vencida", o valor confirmado substitui o previsto, e a incluída em fatura ou dívida não oferece "Realizar". A Agenda diz "Já negativo" quando o saldo já está abaixo de zero, em vez de anunciar uma data.
  - *FINUX-48, consistência entre telas (em produção em 20/12/2026, `5c19ba4`).* `CrossScreenConsistencyTests` lê um mês sintético pelos contratos de cada tela e falha se saldo, fatura, limite, meta, consumo ou compromisso divergirem. As diferenças de escopo legítimas estão declaradas no teste, com a conta que as explica. Na primeira execução achou um defeito real, já corrigido: "Fora do cartão", na Visão Geral, chamava de prevista a conta que Previsões e Agenda mostram como agendada no banco.
  - *FINUX-46, risco mensal com gradação (em produção e conferida em 20/12/2026, `a334106`; issue #21 fechada).* Os seis meses usam os estados do veredito da Visão Geral, pela mesma regra do servidor: saldo zero é coberto, uso igual ao limite ainda depende de crédito e só passar do limite é insuficiência. Sem limite cadastrado, o mês diz que faltam dados. Com todas as contas, vale a pior conta, identificada pelo nome. "Meses de maior risco" mostra só o pior nível presente.
  - *FINUX-47, calendário de dias úteis (em produção e conferida em 20/12/2026, `a334106`; issue #22 fechada).* A aba Dias úteis desconta os mesmos feriados de São Paulo da previsão de receita e os lista separados dos dias da pessoa. O limite de dias faturáveis não desconta o feriado do sistema, que pode ter sido trabalhado.
  - *FINUX-49, vocabulário financeiro (em produção e conferida em 20/12/2026, `a04b612`; issue #24 fechada).* "Metas" do menu virou "Objetivos" (endereço `/objetivos`; `/metas` continua valendo). Cartões não mostra mais datas `AAAA-MM-DD` nem "obrigações não conciliadas", "Fechada oficial" ou "Provisória". Na Agenda, o caixa é "Entrou na conta" e "Saiu da conta"; no Orçamento e no Plano mensal, "Consumo" e "Meta" (limite é só o do banco). A Visão Geral explica em uma linha os três resultados do mês.
  - *FINUX-50, componentes-base, parte 1 de 5 (em produção e conferida em 20/12/2026, `a04b612`; issue #25 segue aberta).* `PageHeader` e `MonthNavigator` em `components/ui/`, com testes de teclado e de estados. Orçamento e Recorrências passam a ter um só título e um só botão principal; o CSS do cabeçalho antigo do Orçamento foi removido. Faltam: abas e alternador, etiqueta, barra de orçamento e lista com menu de ações.
  - *FINUX-50, componentes-base, parte 2 de 5 (em produção e conferida em 20/12/2026, `24d070a`; issue #25 segue aberta).* `Tabs` (setas, Home e End; só a aba escolhida no Tab; no celular a faixa desliza até ela) e `Segmented` (botões de opção nativos). Usados em Planejamento, Automação, Cartões, recuperação da projeção e no filtro de Lançamentos; os quatro estilos antigos saíram do CSS. Faltam: etiqueta, barra de orçamento e lista com menu de ações.
  - *FINUX-50, componentes-base, parte 3 de 5 (em produção e conferida em 21/12/2026, `761177a`; issue #25 segue aberta).* `Tag` substitui `.badge`, `.ov-tag` e `.budget-badge` em 23 telas: neutra por padrão, amarela para atenção e vermelha para problema; os verdes de "concluído" saíram. Também saíram os últimos "Provisória" e "Parcialmente paga" da aba Resumo de Cartões. Faltam: barra de orçamento e lista com menu de ações.
  - *FINUX-50, componentes-base, parte 4 de 5 (em produção e conferida em 21/12/2026, `ed1a9fd`; issue #25 segue aberta).* `BudgetBar` une as três barras de orçamento (meta no Orçamento, linhas do Orçamento mensal e resumo PF da Visão Geral): realizado cheio, ainda previsto claro e, quando o projetado passa da meta, o trecho do excesso em atenção a partir do corte da meta. As linhas do Orçamento mensal e a meta no Orçamento passam a mostrar o previsto e o excesso; antes só uma barra de percentual. Falta: lista com menu de ações.
  - *FINUX-50, componentes-base, parte 5 de 5 (implementada em 21/12/2026, fora de produção; issue #25).* `FinancialList` (tabela no computador; no celular, nome e valor numa linha e o resto na seguinte; a linha inteira abre o detalhe; 25 por página; cabeçalho com a quantidade do filtro) e `ActionMenu` ("Mais ações": setas, Home, End, Esc e Tab; o foco volta ao botão; destrutivas em vermelho). Usados nas páginas-piloto: a tabela de Recorrências virou `FinancialList`; no detalhe da recorrência só "Editar" fica à vista e Pausar, Encerrar e Arquivar vão para o menu; no cartão de meta do Orçamento, "Editar" e "Arquivar meta" vão para o menu. O total do filtro fica para quando o servidor o fornecer (o navegador não soma dinheiro).
  - *Conferido em produção em 20/12/2026.* 31 leituras de dez/2026 e jan/2027 comparadas antes e depois: saldos, faturas, limites, realizado e projetado iguais; mudaram só o planejado de "todas as contas" e os percentuais sobre base incompleta, como previsto. Metas e previsões batem entre as telas. A conferência achou "Planejado: Não definido" abaixo da meta quando só uma conta está escolhida; agora a tela diz que a meta é do mês inteiro.
- **Parciais.** FINUX-13 (cobertura de despesas essenciais indisponível), FINUX-17 (composição do fluxo de caixa detalhada item a item; demais indicadores ainda sem detalhamento), FINUX-32 (D9, D10, compreensão em 10 segundos e leitor de tela) e FINUX-33 (demais telas).
- **UX mobile.** Nas capturas de 390×844, a Visão Geral tem cerca de 5,5 alturas de tela e a primeira ação começa por volta de 1,6 tela. As respostas de decisão (disponibilidade segura, menor saldo projetado, saída do cheque especial) ficam no bloco recolhido "Saúde financeira e disponibilidade". O mobile é a composição desktop empilhada. Decisão proposta: visão mobile dedicada (FINUX-35), sem backend separado.
- **Novos itens.** FINUX-34 a FINUX-40 acima.

### Desempenho da Visão Geral (FINUX-38)

Medição de 18/12/2026 em produção, só em leitura, pelo navegador, na rede local e sem simular 4G nem processador de celular. Metas: resposta com p95 abaixo de 1,5 s e LCP no celular (p75) abaixo de 2,5 s.

| Medida | Amostra | Resultado | Meta |
| --- | --- | --- | --- |
| Visão Geral isolada, conta principal, mês corrente | 30 | p50 1,21 s · p95 1,36 s | Cumpre |
| Visão Geral isolada, consolidado | 12 | p50 1,70 s · p95 1,87 s | Não cumpre |
| Visão Geral com as consultas pesadas da abertura em paralelo | 8 | mediana 1,70 s · máximo 2,06 s | Não cumpre |
| Primeira abertura da sessão de medição, em tela larga | 1 | 3,01 s (seis meses: 4,11 s) | Não cumpre; amostra única |
| LCP em 390×844, com os arquivos da tela já em cache | 5 | mediana 2,14 s · p75 2,30 s · máximo 2,52 s | Cumpre, só nestas condições |

- O LCP é o bloco "Hoje" e acontece logo que a Visão Geral responde. A abertura faz 13 chamadas à API; três delas só começam depois dessa resposta (saldos, categorias e projeção mensal).
- **Arquivos sem compressão.** O nginx entrega o JavaScript (981 KB) e o CSS (134 KB) sem gzip; o JavaScript comprimido teria 260 KB. Cada publicação muda o nome dos arquivos, então o celular baixa tudo de novo.
- **Consulta repetida.** O guia de configuração pede `budget-summary` em toda abertura (1,1 s isolada) para saber se há meta, dado que a Visão Geral do mês corrente já traz. Sem ela, a mediana da Visão Geral em paralelo cai de 1,70 s para 1,34 s.
- **Planejamento de seis meses.** Leva 2,1 s isolado e começa junto com a Visão Geral; no celular, o conteúdo dele está em "Análise do mês", recolhido.
- **Consolidado.** O excesso sobre a conta principal está no Plano × Realizado e no orçamento PF (cerca de 0,4 s a mais).
- **Contrato resumido para o mobile:** não se justifica agora. Os ganhos acima vêm antes e valem para os dois layouts.

Em produção em 18/12/2026 (`1f524f8`):

- **Compressão** em `deploy/nginx.conf`, só para `/assets/`; as respostas da API ficam fora. Em um nginx local com a mesma configuração, JavaScript de 981 para 258 KB e CSS de 137 para 24 KB, com conteúdo idêntico ao original.
- **Guia sem a consulta repetida:** a etapa da meta usa o orçamento PF que a Visão Geral já trouxe. `budget-summary` só é pedido depois da resposta, e apenas quando ela falha, vem sem orçamento PF ou é de outro mês. As demais etapas continuam independentes.

Medição depois da publicação, nas mesmas condições (rede local, sem simular 4G):

| Medida | Amostra | Antes | Depois |
| --- | --- | --- | --- |
| JavaScript + CSS baixados | 1 | 1.118 KB | 283 KB |
| Visão Geral com as consultas pesadas da abertura em paralelo | 8 antes, 10 depois | mediana 1,70 s · máximo 2,06 s | mediana 1,46 s · máximo 2,08 s |
| LCP em 390×844, arquivos em cache | 5 | mediana 2,14 s · p75 2,30 s · máximo 2,52 s | mediana 1,90 s · p75 2,06 s · máximo 2,58 s |

O pior caso não melhorou. A primeira abertura depois do deploy levou 5,8 s na Visão Geral (amostra única, servidor recém-iniciado).

**Seis meses depois da Visão Geral** (em produção em 18/12/2026, `4a10391`): a consulta começa quando a Visão Geral responde ou falha. Simulação da nova ordem das chamadas em produção, só em leitura, 10 repetições alternadas:

| Chegada, desde a abertura | Ordem anterior | Nova ordem |
| --- | --- | --- |
| Visão Geral | mediana 1,36 s · máximo 1,78 s | mediana 1,23 s · máximo 1,41 s |
| Saldos e recuperação | mediana 2,04 s | mediana 1,95 s |
| Evolução de seis meses | mediana 2,43 s · máximo 2,91 s | mediana 3,46 s · máximo 4,59 s |

A evolução fica abaixo da primeira tela no desktop e recolhida no celular.

Medido depois da publicação, em 390×844 e 5 cargas: LCP com mediana de 1,50 s, p75 de 1,53 s e máximo de 1,97 s (antes do FINUX-38: 2,14 s, 2,30 s e 2,52 s).

**Deslocamento do "Hoje" no celular** (em produção em 18/12/2026, `601327b`): o CLS em produção caiu de 0,51 para 0,01 (3 cargas). Antes era de 0,51 (recomendado: até 0,1), porque o bloco ocupava 119 px carregando e 515 px depois e empurrava "Próximas ações". O carregamento agora tem a composição do bloco pronto (veredito, quatro dados e atalhos), e o cabeçalho do celular reserva a linha do selo de sincronização. Com dados sintéticos, o CLS total foi de 0,75 para 0,11 em 390 px com cheque especial, de 0,63 para 0,11 sem ele e de 0,83 para 0,12 em 360 px. Metade do que sobra é a entrada do guia de configuração. Se a Visão Geral falha, o bloco encolhe (CLS de 0,35). No desktop o CLS sintético é de 0,20 e não foi tratado.

**Cabeçalho que empurrava a tela** (em produção em 19/12/2026, `f9d620d`). Medido em produção antes da correção: CLS de 0,107 em 375 px e de 0,55 em 1280 px. O selo de sincronização só aparecia com os dados (e em duas linhas no celular), e a conta e a contagem do sino mudavam a quebra do cabeçalho. Agora o lugar do selo é reservado, o texto dele é curto no celular e a quebra depende só da largura. No desktop, outra parte do número vinha da troca da tela de entrada pelo orçamento, que reaproveitava o mesmo elemento: ele passou a ser trocado, sem mudança visível. CLS com dados sintéticos, antes → depois:

| Largura | 320 | 375 | 390 | 768 | 1024 | 1280 | 1536 | 1920 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Antes | 0,09 | 0,12 | 0,08 | 0,20 | 0,28 | 0,44 | 0,36 | 0,57 |
| Depois | 0,08 | 0,08 | 0,08 | 0,08 | 0,01 | 0,03 | 0,02 | 0,03 |

O que sobra no celular é a altura das próximas ações, que varia com o texto de cada aviso.

Conferido em produção: 375 px 0,107 → 0,078; 1280 px 0,55 → 0,144; 1536 px 0,063 (sem medida anterior).

**Cartões de saldo e gráfico** (em produção em 19/12/2026, `f5dd008`). O 0,144 em 1280 px vinha principalmente do gráfico "Evolução do saldo", que reservava 271 px e ocupava 458; os cartões de saldo cresciam 22 px e somavam pouco. Agora o carregamento tem a mesma estrutura da tela pronta: área do gráfico, eixo, tabela recolhida, menor saldo e as linhas do texto de apoio, que quebra conforme a largura. CLS com dados sintéticos, `f9d620d` → nova versão: 320 px 0,08 → 0,08; 375 px 0,08 → 0,05; 390 px 0,08 → 0,05; 768 px 0,11 → 0,01; 1024 px 0,01 → 0,00; 1280 px 0,03 → 0; 1536 px 0,02 → 0; 1920 px 0,04 → 0. Conferido em produção, com dezembro: 1280 px 0,144 → 0 (duas medições); 1536 px 0,063 → 0; 375 px 0,078 → 0,002.

**Divisão do JavaScript** (implementada em 19/12/2026, fora de produção). O arquivo único tinha 987 KB (262 KB comprimido): 21% do React, 16% da Visão Geral e o resto das outras 14 telas, que a abertura não usa. Agora cada tela tem o próprio arquivo (`components/screens.ts`) e o React fica em um arquivo que não muda entre publicações: a abertura depois de um deploy baixa 70 KB de JavaScript em vez de 255 KB. p75 do LCP com dados sintéticos, 390×844, processador 4 vezes mais lento, 6 cargas por caso:

| Rede | Depois de um deploy, antes → depois | Em cache, antes → depois |
| --- | --- | --- |
| Rede local | 2,14 → 1,82 s | 1,77 → 1,66 s |
| 4G comum | 3,44 → 2,97 s | 2,34 → 2,32 s |
| 4G lento | 4,25 → 3,06 s | 2,45 → 2,36 s |

Com os arquivos em cache, a diferença está dentro da variação. Na primeira publicação com a divisão o React ainda é baixado uma vez: 1,92 s, 3,22 s e 3,70 s.

- **Aba aberta durante um deploy:** o arquivo da versão antiga deixa de existir. Se o servidor responde, a página recarrega uma vez, na mesma tela; sem conexão ou na segunda falha, a área da tela mostra o erro e "Recarregar a página", com o menu no lugar. Testado no navegador com uma versão antiga aberta.
- **Ordem do CSS:** continua um arquivo só, com a ordem fixada em `screenStyles.ts`; as regras ficaram na mesma ordem de antes. CSS novo de uma tela entra nessa lista.
- **Outras telas adiantadas:** baixam em sequência quando a Visão Geral e os seis meses terminam, sempre depois do LCP nas medições. Depois disso, trocar de tela leva cerca de 10 ms, como antes; aberta antes disso, uma tela espera o próprio arquivo.
- **Contrato:** `layout-tests/ScreenSplitting.test.ts` falha se a abertura voltar a importar uma dessas telas ou se um CSS ficar de fora da ordem.

Mesmo dividido, o 4G depois de um deploy fica perto de 3,0 s, acima da meta de 2,5 s.

**Primeira abertura após o deploy** (em produção em 18/12/2026, `9ce454e`): a primeira Visão Geral, aberta 14 s depois do fim do deploy, levou 2,5 s (uma medição; nas três cargas seguintes, de 1,4 a 2,6 s). Antes levava 5,8 s, 6,2 s e 8,2 s nas três publicações de 18/12, contra cerca de 1,3 s com o servidor aquecido. Num processo novo, a primeira leitura paga a compilação do código e a montagem das consultas. Agora a API, depois de já estar no ar, lê sozinha uma vez a Visão Geral e os seis meses do mês atual, em segundo plano e sem gravar nada. Medição local com dados sintéticos (3 processos por caso): primeira Visão Geral de 2,5–3,2 s para 1,0–1,1 s; aberta durante o aquecimento, 1,4–1,6 s. O tempo até `/health/ready` não mudou. Pré-compilar a imagem ganhava só cerca de 15% e mais que dobrava a aplicação. Desliga com `OVERVIEW_WARMUP_ENABLED=false`.

**Marcação das conexões** (em produção em 18/12/2026, `75546e6`): a proteção do "zerar orçamento" enviava uma marcação ao banco a cada conexão aberta, mesmo em leituras, e só as gravações a usam. As leituras deixaram de enviá-la; a marcação de cada transação continua e basta para barrar a gravação atrasada. Com dados sintéticos, a Visão Geral passou de 478 para 316 operações no banco e, em Linux, de 187 para 167 ms; seis meses, de 224 para 201 ms. Sete leituras comparadas antes e depois têm respostas idênticas. Em produção (medianas de 25 leituras antes e 50 depois): Visão Geral de 1,21 para 1,11 s, consolidado de 1,68 para 1,59 s e seis meses de 2,12 para 2,00 s.

Falta, nesta ordem:

- **Tempo do servidor em produção** (em produção, 19/12/2026, `21035be`): a Visão Geral leva cerca de 1,1 s. Duas causas somadas: o processador do servidor faz o mesmo cálculo na metade da velocidade da máquina de desenvolvimento (875 contra 440 ms), e cada abertura faz cerca de 550 operações no banco. Não é falta de cache, troca de conexões nem rede. Com 2.275 importados fictícios, a leitura local tem 409 consultas, 225 delas repetidas com os mesmos parâmetros. Protótipo descartável (mediana de três rodadas): 373 ms hoje; 319 ms lendo dos importados só as linhas e colunas usadas; 250 ms reaproveitando leituras repetidas na mesma requisição; 228 ms com as duas, sempre com respostas iguais. Implementado: janela de leituras repetidas por requisição (`IRequestReadSharing`) para obrigações fixas, camadas do orçamento, conciliação de saldo, Pix com cartão e participação no orçamento. Cada reaproveitamento confere o retrato do PostgreSQL (`pg_current_snapshot`): havendo gravação, a leitura volta ao banco. A conciliação deixou de ler os lançamentos de cartão, e a projeção dos cartões lê só as colunas usadas (todas as linhas: a compra efetiva prova que a assinatura já foi cobrada). Medianas de três rodadas em Linux, dados fictícios: Visão Geral de 361 para 274 ms (410 para 320 consultas), consolidado de 539 para 421 ms (627 para 462) e seis meses de 584 para 530 ms, com respostas iguais. Em produção, medianas de 25 leituras no mesmo dia, antes e depois: Visão Geral de 1,13 para 0,89 s (p95 de 1,24 para 0,96 s), consolidado de 1,57 para 1,18 s (p95 de 1,77 para 1,28 s) e seis meses de 2,00 para 1,91 s, sem nenhum valor diferente nas respostas. Seis meses em produção, 19/12/2026, `233b953`: com receita PJ, repasse e cheque especial configurados, eram 936 consultas, 755 repetidas (a projeção da conta PF calculada duas vezes e os cartões lidos oito vezes). Protótipo com as janelas da Visão Geral e uma única transação de leitura: de 977 para 218 ms (274 consultas), com respostas iguais nos três escopos. `IConsistentReads` abre as janelas dentro de uma transação somente leitura, que impede combinar dados de momentos diferentes: um pagamento gravado durante o cálculo entra inteiro na leitura seguinte. A simulação financeira usa o mesmo caminho. Em produção, medianas de 20 leituras no mesmo dia, antes e depois: conta principal de 1,84 para 0,48 s (p95 de 1,93 para 0,65 s), consolidado de 2,07 para 0,60 s e conta PJ de 1,86 para 0,49 s, sem nenhum valor diferente nas respostas.
- **Primeira abertura depois de um deploy no celular:** no 4G, o LCP fica entre 3,4 e 4,3 s (p75). Pesa o JavaScript em um arquivo único.

**Rede móvel simulada** (19/12/2026, `ab4775b`). Ambiente local descartável, com a tela e o nginx da versão em produção, respostas fictícias com os tamanhos e tempos de espera observados em produção, tela de 390×844 e processador 4 vezes mais lento que o da máquina de teste. Latência, banda e início lento do TCP foram simulados por conexão, sem perda de pacotes. São 9 a 17 aberturas por caso.

| Rede (latência · descida) | LCP com os arquivos em cache, mediana · p75 | LCP na primeira abertura depois de um deploy, mediana · p75 |
| --- | --- | --- |
| Rede local (5 ms) | 1,75 s · 1,83 s | 2,08 s · 2,15 s |
| 4G bom (70 ms · 12 Mb/s) | 2,17 s · 2,30 s | 2,88 s · 3,06 s |
| 4G comum (170 ms · 9 Mb/s) | 2,90 s · 2,93 s | 3,88 s · 4,07 s |
| 4G lento (150 ms · 1,6 Mb/s) | 2,88 s · 2,93 s | 4,82 s · 5,04 s |
| 3G (300 ms · 1,6 Mb/s) | 4,01 s · 4,13 s | 6,30 s · 6,38 s |

- **Com os arquivos em cache, pesa a latência, não a banda:** o 4G comum e o lento dão o mesmo tempo. Antes de pedir a Visão Geral, a tela faz três chamadas em fila (`/api/me`, `/auth/csrf` e `/api/me/financial-workspace`), cada uma com uma ida e volta.
- **Depois de um deploy, pesa o JavaScript:** são 258 KB em um arquivo único, baixado inteiro a cada publicação (cerca de 1,9 s a mais no 4G lento).
- **O CLS não é problema:** 0,03 em todas as redes.

Hipóteses testadas só nesse ambiente, p75 do LCP em cache (7 a 8 aberturas):

| Hipótese | 4G comum | 4G lento |
| --- | --- | --- |
| Situação atual | 2,93 s | 2,93 s |
| Comprimir as respostas da API (de 181 para 34 KB por abertura) | 2,83 s | 2,76 s |
| Pedir sessão e CSRF junto com a página | 2,52 s | 2,54 s |
| As duas acima | 2,53 s | 2,44 s |
| Pedir sessão, CSRF e orçamento junto com a página | 2,38 s | 2,38 s |

**Sessão e orçamento pedidos junto com a página** (em produção em 19/12/2026, `6255bda`; conferido na rede de casa, em 375×812: o pedido da Visão Geral passou a sair aos 87 ms, antes aos 139 ms, e a abertura não pede mais o token CSRF. LCP mediano de 1,13 → 1,07 s, dentro da variação: o ganho esperado é na rede móvel). `GET /api/me/financial-workspace` só lê o orçamento pessoal que já existe e responde 204 no primeiro acesso; o `POST`, que cria, continua exigindo o token CSRF e só é usado nesse caso ou quando a leitura falha. O `index.html` adianta essa leitura e a de `/api/me` com `rel="preload"`, e o navegador reaproveita as respostas. O token saiu da abertura normal. Comparação com a versão anterior, alternando as duas a cada abertura (9 de cada por caso), p75 do LCP:

| Rede | Em cache, antes → depois | Depois de um deploy, antes → depois |
| --- | --- | --- |
| Rede local | 1,83 → 1,86 s | 2,44 → 2,36 s |
| 4G bom | 2,18 → 2,09 s | 2,78 → 2,75 s |
| 4G comum | 2,97 → 2,40 s | 3,88 → 3,42 s |
| 4G lento | 2,79 → 2,39 s | 4,83 → 4,32 s |
| 3G | 3,88 → 2,96 s | 6,04 → 5,25 s |

No 4G comum, no lento e no 3G, a versão nova foi mais rápida nos 9 pares, com e sem cache. Na rede local a diferença é ruído. Reaproveitamento conferido só no Edge (mesmo motor do Chrome); um navegador que não o faça repete dois pedidos pequenos. O visitante sem sessão faz um pedido a mais, respondido com 401.

Nenhuma das hipóteses da tabela anterior basta na primeira abertura depois de um deploy (p75 de 3,4 a 4,5 s): ali é preciso também dividir o JavaScript, o que não foi medido. Não foram medidos: celular real, perda de sinal, a latência da VPN ou do acesso externo e a consulta de DNS.

### Referências de layout e design system

A [T12.3](T12.3-dashboard-folio.md) documenta a composição escura inspirada no Folio e os pontos de quebra por largura de conteúdo. As [capturas comparativas](folio-dashboard-capturas/) fornecem a referência de regressão. Hoje o shell autenticado tem uma paleta azul própria, a Visão Geral usa tokens locais do Folio e o favicon é um SVG separado. A direção proposta é aproveitar a hierarquia do Folio, usar o azul e o verde do ícone como referências de marca e reservar papéis semânticos distintos para ações, estados financeiros e séries dos gráficos.

A [diretriz de UX](DIRETRIZ-UX-INTELIGENCIA-FINANCEIRA.md) orienta a hierarquia da informação e o aceite. Composição e aparência podem ser validadas com dados sintéticos. A liberação de indicadores novos segue as dependências de confiabilidade P0 e usa o contrato financeiro compartilhado entre desktop e mobile.


### Entrega FINUX-28 a FINUX-33

Detalhes em [FINUX-28-33-design-system.md](FINUX-28-33-design-system.md).

- **28.** Marca versionada (carteira azul) no favicon, manifesto, login/cabeçalho e barra lateral. Conferência do recorte no consentimento OAuth e instalação em dispositivo real continuam a verificar.
- **29.** Tokens semânticos de superfície, texto, borda, foco, ação, estado e séries, com escalas de espaçamento, raio e tipografia. Contraste WCAG validado por teste nos três temas.
- **30.** `FinancialAmount`, `FinancialKind`, `FinancialMetric` e estados de dado parcial e indisponível, com vitrine executável em teste.
- **31.** Composição desktop e mobile da Visão Geral documentada e coberta pelos testes de layout existentes.
- **32.** Capturas e medições com dados sintéticos em `docs/finux-capturas/`, com os defeitos D1 a D8 corrigidos (em D6 ficou de fora o gráfico da Agenda, que tem tabela equivalente); D9 e D10 pendentes. Compreensão em 10 s e leitor de tela real ficam pendentes.
- **33.** Movimentações, Agenda (detalhe), Orçamento e Planejamento (competência) reutilizam os componentes. Migração completa das demais telas fica para uma próxima rodada.

### Entrega FINUX-21 a FINUX-27

- **21–22.** A evolução compara receitas e consumo planejados, realizados e projetados por competência. Os alertas detalham evidências e alternativas quando a fonte fornece mais de uma causa.
- **24.** Manifesto instalável, ícone e aviso de navegação offline. O botão «Instalar Saldo360» aparece quando o navegador oferece a instalação. O worker não usa armazenamento para dados do orçamento. Validado no Edge com viewport móvel, rede limitada e CPU emulada. A instalação em dispositivos reais continua a verificar.
- **25–27.** Em Saúde financeira, avaliações pessoais por data comparam patrimônio informado. O planejador calcula meta, cobertura de reserva líquida e cobertura das despesas essenciais pela renda independente informada. A meta de emergência existente orienta o preenchimento. A série é temporária. A cobertura automática depende de dados de avaliação para bens, investimentos e passivos.

### P0 — Compras internacionais no cartão

- A leitura da Pluggy preserva valor e moeda originais e usa o valor na moeda da conta quando o cartão está em BRL e o débito foi efetivado. Compras sem valor BRL verificável ficam em revisão. O débito em moeda estrangeira com valor em BRL é compra mesmo quando o emissor usa operação genérica ou o rotula como transferência. Movimentos anteriores ao início da importação não pedem mais decisão, e os que já estavam na fila saem dela sem serem contabilizados. Em 15/12/2026 a fila tinha cinco casos: quatro anteriores ao início da importação e um de setembro; a sincronização seguinte resolveu os cinco, conferido em produção em 16/12/2026. [Issue #9](https://github.com/doublesilva/Saldo360/issues/9)

### P0 — Pagamentos e créditos de fatura

- A projeção e o pagamento manual usam o saldo da fatura fechada informado pelo emissor e consideram pagamentos em BRL com data até hoje. Valores do emissor e do caixa podem representar a mesma quitação, então prevalece o maior total. Se a fatura ainda tiver saldo e o total confirmado pelo emissor superar o registrado no caixa, a API pede conciliação antes de aceitar outro pagamento manual. Um débito integrado posterior registra a saída de caixa sem duplicar o pagamento projetado. O crédito do cartão que chega depois do pagamento registrado é reconhecido como evidência dele e sai da revisão, inclusive quando o emissor não identifica a operação. Os casos que estavam na fila em 15/12/2026 foram resolvidos e conferidos em produção em 16/12/2026. No cartão, um item anterior ao início da importação entra quando o banco o cobrou numa fatura cujo ciclo inteiro é posterior a esse início (parcela ou crédito lançado com atraso); a fatura que já estava em andamento continua como histórico. [Issue #8](https://github.com/doublesilva/Saldo360/issues/8)

### P0 — Financiamento de fatura e Pix no cartão

- A identificação da série exige parcelas válidas com números distintos. Créditos e registros cancelados ficam fora da evidência usada na importação e na projeção. Pix e boletos com meio de pagamento informado e categoria de consumo reconhecida viram compras do cartão. Créditos sem correspondência e débitos de finalidade incerta vão para revisão. O Pix pago com o cartão é ligado à despesa que já está na conta quando o banco mostra as duas pontas ("Crédito liberado para Pix" e "Pix enviado com cartão", mesmo valor) na mesma conexão da cobrança, até três dias depois dela. A cobrança à vista exige o valor exato; a parcelada, total entre o principal e o principal mais 10% por parcela; com mais de um par possível decide o nome do favorecido e, sem decisão, nada é ligado. A fatura não muda: só o consumo do orçamento desconta o principal, e o que passa dele (juros) continua contando. A ligação é calculada na leitura (`CardPixFunding`), sem gravar nada: se a despesa da conta for cancelada ou ignorada, a cobrança volta a contar inteira. O Pix à vista com essa evidência sai da revisão. Em Lançamentos, o detalhe da cobrança e o cabeçalho da fatura explicam o valor descontado (`alreadySpent`). Seguem pendentes a homologação em produção e a separação entre principal e juros no financiamento de fatura, que o banco não informa. [Issue #10](https://github.com/doublesilva/Saldo360/issues/10)

### P0 — Transferências próprias com datas divergentes

- O Pix pode ser conciliado entre contas bancárias distintas vinculadas ao mesmo orçamento quando há um único débito e um único crédito, com valor e identificador de ponta a ponta iguais. A janela é configurável em `Pluggy:PixTransferReferenceWindowDays` e começa em um dia. A transferência usa a data contábil do débito e preserva as datas importadas. Sem o identificador, o par com até um dia de diferença continua só sugerido: o usuário pode confirmá-lo na revisão, com a mesma regra de data, ou dizer que não é transferência. Nos dados reais nenhum banco enviou o identificador de ponta a ponta desde setembro de 2026, então hoje a confirmação é o único caminho. O caso de 14 e 15/09/2026 foi confirmado pelo usuário e conferido em produção em 20/12/2026. [Issue #11](https://github.com/doublesilva/Saldo360/issues/11)

### P1 — Operações bancárias estruturadas

- Tarifas bancárias, juros do cheque especial e rendimentos recebem classificação pelo código da operação e pela direção, quando a categoria correspondente já existe no orçamento. A regra preserva a revisão de resgates e operações de crédito sem contraparte comprovada. Luz, água, tarifas e juros usam também as categorias padrão do sistema ("Contas da casa", "IOF e tarifas", "Juros e multas"). Telefonia em débito de convênio, roupa, lazer, cinema e hospedagem só são classificados com uma segunda evidência: marketplace, Pix a terceiros, empréstimo e a categoria genérica "Compras" seguem para revisão. Publicado e fila reprocessada em 16/12/2026: 21 itens saíram da revisão (de 246 para 225), sem mudança em valores, datas, categorias manuais ou projeções. O contador "Por regras" do resumo não incluía os itens em que a regra definiu uma categoria; corrigido no mesmo dia. A maior parte da fila depende de aprender pela descrição (issue #13), porque o banco não envia o nome do estabelecimento. [Issue #12](https://github.com/doublesilva/Saldo360/issues/12) [Tipos documentados pela Pluggy](https://v2.docs.pluggy.ai/pt/docs/products/transactions)

### P1 — Auditoria do reprocessamento histórico

- A prévia de reprocessamento apresenta os motivos pendentes e permite paginar os movimentos. O relatório compara os totais das contas integradas por escopo PF/PJ e as mudanças nas obrigações, pagamentos e saldos de fatura por competência. A prévia é desfeita ao final de cada consulta.
- O botão de reprocessamento usa um job identificado por orçamento e chave da operação. O checkpoint com horários e contagens é confirmado na mesma transação que as alterações financeiras. Após falha, a mesma chave permite repetir a transação inteira. Após sucesso, retorna o resultado registrado. O resultado pode ser consultado via `GET /api/financial-workspaces/{workspaceId}/pluggy-integration/recovery/jobs/{jobId}` pelo dono do orçamento. [Issue #15](https://github.com/doublesilva/Saldo360/issues/15)

- Análise de 16/12/2026 com dados reais, só em leitura: reprocessar o histórico não criaria nem mudaria nenhum registro, total PF/PJ ou fatura. Os dois "exige decisão" de pagamento de fatura eram falsos. Três correções implementadas: o crédito do cartão já comprovado pelo débito do banco não pede decisão na prévia; a parcela de financiamento de fatura com série comprovada vai para a categoria "Financiamento" existente (sem ela, segue em revisão); e as compras de marketplace são reunidas por loja para revisão em lote. Publicado e conferido em produção em 16/12/2026: fila de 227 para 223 (três parcelas de financiamento e um hábito aprendido), prévia sem falsa decisão e nenhum valor, data ou escolha manual alterado. O restante da fila depende de decisão do usuário. [Issue #15](https://github.com/doublesilva/Saldo360/issues/15)

### P1 — Revisão agrupada de categorias

- A revisão mostra até 40 grupos recorrentes por conta, descrição normalizada, tipo e direção do movimento, operação e motivo. Grupos de até 100 movimentos permitem selecionar e confirmar uma categoria após a prévia. Para compras no cartão com estabelecimento e ramo identificados, o usuário pode ensinar a categoria na mesma conta. A sincronização e a categorização local reaproveitam apenas uma decisão inequívoca em registros ainda sem categoria. Seguem pendentes a revisão gerenciável das regras aprendidas e a homologação dos casos históricos. [Issue #13](https://github.com/doublesilva/Saldo360/issues/13) [Issue #14](https://github.com/doublesilva/Saldo360/issues/14)
- A revisão mostra até três amostras por grupo. Para compras de restaurantes, os MCCs 5812 e 5814 podem preencher uma categoria ativa do orçamento antes da IA quando faltar uma categoria conhecida do provedor. Demais MCCs seguem o fluxo normal. [Manual de estabelecimentos da Visa](https://www.visa.com/vcom-assets/content/dam/VCOM/download/merchants/visa-merchant-data-standards-manual.pdf#page=73)
- O aprendizado também funciona pela descrição, porque o banco não informa estabelecimento nem ramo. A identidade é conta, operação e descrição sem o sufixo de parcela ou data, só para despesas em compra com cartão e débito de convênio. Há três níveis: ensinado pelo usuário no grupo; hábito, com três ou mais escolhas e 90% iguais (parcelas da mesma compra valem uma escolha, e "Outros" não ensina); e sugestão preenchida, com uma ou duas escolhas, que só vale depois de confirmada. Marketplace, Pix, transferência, boleto, crédito e descrição genérica nunca ensinam. Desativar fica registrado, para o hábito não voltar sozinho. Na simulação de 16/12/2026 com dados reais, o hábito não reduz a fila existente; o ganho vem de uma decisão por grupo repetido. [Issue #13](https://github.com/doublesilva/Saldo360/issues/13)
- As despesas de marketplace (Mercado Livre, Amazon, Shopee, Magalu, Shein, AliExpress e Temu) são reunidas por loja na mesma conta ou cartão, mesmo com descrições diferentes. Como a loja vende de tudo, a tela lista todos os movimentos com a indicação do banco, permite tirar itens do lote e recalcula o total. O servidor só aceita movimentos desse grupo com o total conferido, e a escolha não ensina categoria para as próximas compras. [Issue #15](https://github.com/doublesilva/Saldo360/issues/15)
- A tela de revisão lista as categorias aprendidas e permite editar ou desativar o reaproveitamento. A edição vale para próximas classificações e preserva as categorias já gravadas. [Issue #13](https://github.com/doublesilva/Saldo360/issues/13)

### P0 — Agendamentos bancários obsoletos (PROJ-03)

- Conciliar pendentes ausentes por identificador na Pluggy, preservar o histórico de importação e permitir descarte explícito na Visão Geral. Reaplicar a verificação aos registros existentes na próxima sincronização da conta.
- O Pix agendado de 14/12 na Itaú PF foi conferido em produção em 16/12/2026: descartado pelo usuário, deixou de ser listado pela Pluggy e está fora das projeções. O débito pendente de uma fatura que outra conta já pagou também deixou de contar no saldo projetado, conferido em produção em 16/12/2026. Ver [PROJ-03](PROJ-03-pendentes-bancarios-obsoletos.md).

### Correções do fechamento e dos indicadores de caixa

| Prioridade | Ajuste | Critério de aceite |
| --- | --- | --- |
| P0 | Resultado de caixa PF (FINUX-05) | Incluir os repasses automáticos PJ → PF em todos os indicadores de caixa PF, uma vez por repasse. Conferir a saída correspondente em PJ e o efeito líquido zero no consolidado PF/PJ. |
| P0 | Diferença de conciliação (FINUX-06) | Reproduzir a diferença de R$ 8.533,78 exibida no dashboard. Discriminar repasses e ajustes de saldo por origem e data de referência e manter visível qualquer residual ainda sem evidência. |
| P0 | Cheque especial no fechamento (FINUX-06 e FINUX-15) | Rastrear os valores exibidos de R$ 16.425,83 e R$ 16.745,18. Usar o mesmo cálculo, escopo de contas e data de referência em todas as seções que exibem o fechamento. |
| P1 | Composição dos indicadores (FINUX-17) | Permitir expandir cada indicador para ver os lançamentos e ajustes que compõem o total, com valor, data e origem. Conferir que a composição soma o total exibido. **Primeira etapa (realizado):** em "Composição do fluxo de caixa", "Ver itens" abre os lançamentos e transferências de receitas recebidas, despesas pagas pela conta (devolução negativa, fatura anterior à importação como despesa), faturas pagas e transferências, por `GET financial-dashboard/composition-items`, com a soma conferida pelo servidor contra o valor da parte (diferença exibida, nunca escondida). **Segunda etapa (previsto):** receitas previstas, despesas pendentes, débitos pendentes do banco, faturas devidas e transferências previstas também abrem os itens, das mesmas fontes que somam o saldo projetado (pendências da Agenda, débito agendado sem previsão, juros e IOF do cheque especial, DAS projetado, receita PJ por horas, repasse projetado, cada fatura como o saldo a desconta, transferências previstas). Item estimado leva o selo "Estimado". Medição em produção (17/12/2026, só leitura): fora as faturas, Agenda + saldos + essas estimativas fecham cada parte prevista de dezembro e janeiro centavo a centavo. **Falta:** detalhar os demais indicadores (orçamento já tem; saldo e resultado usam a composição). |
| P1 | Distinção entre os indicadores (FINUX-10 e FINUX-21) | Identificar resultado orçamentário, resultado de caixa e saldo bancário projetado com rótulos próprios. Mostrar o período de cada resultado e a data de referência do saldo em desktop e mobile. **Implementado na Visão Geral (17/12/2026, só a tela):** no topo, "Resultado de caixa (projetado)" com o período ("01 a 31/12/2026 · saldo inicial de…") e "Saldo bancário projetado" com a data; o card "Movimentação" passou a "Resultado orçamentário", com período (no mês corrente, "01 a 17/12 · realizado até hoje"), a linha "Receitas menos consumo" do servidor e o aviso de que compra no cartão conta pelo consumo, não pelo pagamento da fatura; o bloco "Resultado do mês" mostra o período. Motivo, em produção: outubro tinha caixa 1.472,88 e orçamento 2.489,29 lado a lado, sem nome. Agenda e Plano mensal ficam para FINUX-33. |
| P1 | Classificação do Pix agendado de R$ 4.200,00 (FINUX-01) | Verificar se o Pix é o agendamento cancelado do financiamento da Caixa e conferir o status na origem, a finalidade e a titularidade da conta de destino. Se o cancelamento for confirmado, excluir o agendamento das projeções. Classificar como transferência própria somente com evidência de titularidade das duas contas. |

Implementação local. O caixa usa as transferências previstas da Agenda. A ponte do saldo detalha movimentos por data e separa o ajuste no corte bancário de diferenças remanescentes. O cheque especial usa o saldo projetado da Agenda para o fechamento. Débitos com cancelamento ou exclusão explícita no registro Pluggy ficam fora das projeções. Segue pendente a homologação dos valores relatados e a identificação do registro do Pix de R$ 4.200,00 com dados bancários do caso.

Auditoria de 10/12/2026 (leitura em produção). A diferença entre os dois valores de cheque especial corresponde a uma parcela de IPTU contada duas vezes: o débito automático importado e uma realização manual da previsão avulsa. As previsões avulsas ficavam fora do conciliador, que só avaliava obrigações de recorrência. Os dados foram corrigidos com autorização (realização duplicada cancelada e parcelas vinculadas aos débitos) e a [quitação por débito importado](previsoes.md#quitação-por-débito-importado-do-banco) evita a repetição. A diferença de conciliação relatada não foi reproduzida, porque o estado das contas mudou desde a avaliação.

Homologação de 16/12/2026 (leitura em produção, dezembro a março). Conferem em Visão geral, Agenda, projeção mensal e plano de seis meses: o repasse PJ → PF entra uma vez na PF, sai uma vez da PJ e vale zero no consolidado (FINUX-05); o cheque especial usado e o projetado são os mesmos em todos os blocos (FINUX-06); a reserva tributária é 11% dos recebimentos PJ do mês anterior (FINUX-04). A diferença da conta PF no corte bancário é um débito ainda pendente no banco. Dois erros vieram das faturas e foram corrigidos e conferidos em produção no mesmo dia: fatura dada como vencida quando o emissor abateu estornos posteriores ao fechamento, e pendentes do dia do fechamento que sumiam das duas faturas ([T09.4](T09.4-projecao-cartoes.md), seção 2).

Conta Itaú PJ encerrada (FINUX-06): o saldo final entrou no Nubank PJ em 19/11/2026 como receita e continuava também na conta antiga. Em 16/12/2026, com confirmação do usuário, virou transferência entre contas próprias e a receita foi cancelada; a conta antiga zerou e saiu do consolidado de dezembro, e a base da reserva tributária foi corrigida.

Conciliação do conjunto (FINUX-06): análise de 16/12/2026 em produção, só em leitura. Com as datas de corte já iguais, o conjunto continuava como não verificável porque a receita cancelada acima contava como movimento em revisão, e isso também encurtava o histórico calculável da conta. Correções implementadas:

- O movimento ignorado ou cancelado deixa de contar como revisão e de limitar o histórico quando existe um registro ativo igual (mesma conta, data, valor e direção) que não corresponde a outro movimento do banco. Se esse registro for cancelado, o movimento volta a aparecer.
- A cobertura do mês separa o que aguarda decisão do que o usuário já ignorou. A pendência do planejamento conta somente o que aguarda decisão.
- A diferença igual a um único débito pendente, datado até o corte, aparece explicada com o nome do débito. Ela continua aberta e nenhum ajuste é lançado. Dois débitos iguais são ambíguos e não explicam nada.
- Cada conta é comparada na própria data de corte. O conjunto só fica conferido quando todas as contas conferem, e diferenças opostas não se anulam. A ponte do saldo continua parcial quando as datas diferem.

Resultado em produção em 16/12/2026 (commit `253cd9e`): o conjunto voltou a ser verificável, com a diferença da conta PF explicada pelo débito pendente e a conta PJ conferida. Lançamentos, saldos e projeções ficaram iguais. Depois da sincronização automática de 17/12/2026, o histórico calculável da conta PJ voltou a começar em dezembro de 2025, com referência confiável.

Pix pago com o cartão e itens antigos cobrados em fatura nova (issue #10): conferidos em produção em 16/12/2026, depois da sincronização automática. O Pix pendente saiu da revisão sem decisão manual e a fatura de outubro do cartão PF passou a fechar com o total do banco.

Pix agendado de R$ 4.200,00 (FINUX-01): conferido em produção em 16/12/2026. O agendamento foi descartado pelo usuário, não aparece mais no banco e está fora das projeções. Nenhuma correção é necessária.

Homologação de 19/12/2026 (FINUX-01 e FINUX-03, issue #42). Leitura em produção, versão `f9d620d`, de dezembro de 2026 a maio de 2027, nos recortes PF, PJ e conjunto.

- **Projeções PF/PJ (FINUX-01).** O fechamento de cada mês é o mesmo, sem diferença de centavos, na Agenda mensal, na evolução diária, no plano de seis meses e no planejamento integrado. PF mais PJ é igual ao conjunto nos seis meses, e o repasse que sai da PJ é o que entra na PF. Na PJ, abertura, recebimento, repasse e tributo pago de dezembro resultam no saldo informado pelo banco.
- **Classificação da conta Nubank PJ (FINUX-01).** Confirmada como conta da empresa: está cadastrada como PJ, um Pix da conta PF para o QR Code da empresa foi creditado nela, recebe desde novembro, pela data e pelo valor, os pagamentos mensais que antes entravam na conta anterior, e paga os tributos federais e o empréstimo da empresa. A conta PJ anterior, encerrada, está inativa e não participa das projeções.
- **Recebimento por competência trabalhada (FINUX-03).** O trabalho de novembro foi recebido em dezembro e vinculado à competência certa; a previsão deixou de projetar esse valor, sem duplicar. Os dias úteis das seis competências, de novembro a abril, conferem com o calendário de São Paulo, incluindo o Carnaval e a Sexta-feira Santa. A reserva de cada mês é 11% do recebimento do mês anterior. Nos três últimos pagamentos, o recebido ficou acima do esperado pelos dias úteis e chegou no dia 9 ou 10: a previsão tem sido conservadora.
- **Divergência corrigida: aviso indevido em dezembro.** A tela dizia que mais de uma competência disputava o recebimento, o que não ocorreu. O pagamento de novembro foi o primeiro na conta nova; sem histórico do pagador, ficou como não identificado, a competência de outubro permaneceu vencida e dezembro foi marcado como ambíguo. Saldos e projeções não mudavam. Agora não disputa a competência vencida que tem, no próprio mês de pagamento, uma entrada não identificada que cobre o que falta, nem a que foi paga na conta PJ anterior, já encerrada ([PROJ-06](PROJ-06-previsao-receita-pj-repasse.md)).
- **Limitação.** O Nubank descreve toda entrada com o mesmo texto genérico, sem o pagador. Nessa conta, uma entrada de outra origem pode ser tomada como pagamento do cliente, exceto a transferência entre contas próprias já reconhecida.

### P0 — Baixa automática de débitos recorrentes

- Conferido em produção em 16/12/2026: a Vivo de outubro e a de novembro (R$ 361,00, efetivada em 18/11) foram baixadas sozinhas pelos débitos certos, assim como CEEE (outubro e novembro), DMAE, ASTTI e Crediário Solar (outubro a dezembro). Para outros fornecedores, conferir os identificadores bancários antes de ampliar a cobertura. Ver [PROJ-05](PROJ-05-confirmacao-automatica-pluggy.md#baixa-do-débito-automático-efetivado).

### Entrega FINUX-11 a FINUX-20

- **11–12.** No mobile, o resumo apresenta os mesmos quatro indicadores da Visão Geral, duas prioridades iniciais e um painel recolhível para o fluxo PF/PJ. A barra inferior mantém os cinco destinos com rótulos mais curtos para Movimentações e Planejamento.
- **13–17.** A central de saúde reúne liquidez, caixa, orçamento PF, cheque especial e a meta ativa de emergência priorizada. A disponibilidade usa o menor saldo diário sem receitas inferidas e é limitada ao saldo próprio conciliado na data de referência. Quando faltar evidência, o indicador fica indisponível. A recuperação informa a primeira data sustentada até o fechamento quando verificável, com acesso à trajetória do Planejamento. A cobertura de despesas essenciais permanece indisponível até existir base adequada.
- **18–20.** Planejamento → Cenários configuráveis oferece simulações temporárias de compra, redução e renegociação, sobre a base de seis meses. Compra distribui centavos entre parcelas. Redução e renegociação só retiram valores comportados pela natureza de compromisso correspondente na Agenda. A proposta de renegociação compara valores nominais, incluindo juros e encargos informados nas parcelas e separando a entrada. O fluxo mostra a janela de seis meses, e os totais de compra e dívida incluem todo o prazo. As simulações de fechamento mensal não estimam CET nem data diária de saída do limite.

### Validação e projeto de FINUX-01 a FINUX-08

A Visão Geral reutiliza na interface o Plano × Realizado da própria resposta. A evolução de seis meses mantém sua consulta por horizonte. O contrato de qualidade expõe divergência de identidade do caixa, diferenças entre snapshots de transferências e motivos de conciliação. A regressão sintética de novembro e dezembro cobre competência trabalhada, data de pagamento e base da reserva. A auditoria dos valores relatados e a classificação da conta Nubank PJ permanecem pendentes de evidências do caso.

- **01 e 06.** Reproduzir dezembro de 2026 com uma fixture anonimizada contendo classificação das contas, saldos de abertura e eventos. Comparar créditos, débitos e fechamento na mesma data e escopo. Registrar diferenças com a composição dos valores e separar saldo próprio, limite e limite utilizado. Confirmar a classificação da conta Nubank PJ pelo cadastro e pela titularidade.
- **02.** `DashboardOverviewService.PlanOnceAsync` já reutiliza Plano × Realizado por escopo e competência dentro da requisição. Comparar os eventos da Agenda e do Plano mensal antes de consolidar as leituras. Preservar a base de consumo do orçamento.
- **03 a 05.** Validar o encadeamento da competência trabalhada de novembro ao caixa de dezembro. Conferir a reserva com os recebimentos efetivos do mês anterior e as obrigações já registradas. Verificar que o mesmo repasse tem saída PJ e entrada PF de valor e data iguais e efeito líquido zero no escopo que inclui ambas as contas.
- **07.** Contrato proposto para a Visão Geral: competência, escopo efetivo, data de referência, instante de cálculo e cobertura por bloco. Usar `Complete`, `Partial` e `Unavailable` com motivos rastreáveis, reaproveitando os estados dos serviços. Distinguir pendentes de decisão e ignorados. Valores indisponíveis são nulos e valores parciais indicam as fontes ausentes.
- **08.** Início reúne saúde, saldo e prioridades (Entender). Agenda liga vencimentos e evolução de caixa às decisões. Movimentações reúne lançamentos, contas, transferências e conciliação (Investigar). Planejamento reúne Plano mensal, orçamento, metas e simulações quando disponíveis (Decidir). Mais reúne automação, conexões e configuração. Usar os mesmos destinos no desktop e na barra inferior mobile, preservar as rotas estáveis e validar acesso ao Plano mensal em até duas interações e rastreio do indicador à origem.

O plano de 12 semanas em ciclos quinzenais é indicativo e depende da auditoria. A sequência proposta é integridade, UX e design, mobile, saúde, simulação e alertas, com validação ao longo dos ciclos. Ver [diretrizes e critérios de aceite](DIRETRIZ-UX-INTELIGENCIA-FINANCEIRA.md).
