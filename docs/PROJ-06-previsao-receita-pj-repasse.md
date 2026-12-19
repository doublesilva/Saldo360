# PROJ-06 — Receita PJ inferida e repasse PJ → PF projetado

Aplica a [Diretriz de automação](DIRETRIZ-AUTOMACAO.md) sobre a [PROJ-01](PROJ-01-projecao-integrada.md): a projeção de seis meses funciona sem configuração manual e o repasse PJ → PF entra sozinho no saldo da PF e na recuperação do limite. **É só planejamento**: nenhuma transferência bancária, lançamento ou previsão é criado, e nada é gravado em leitura.

## O que já existia (PROJ-01) e foi reaproveitado

Receita por horas (valor/hora × horas/dia × dias úteis de São Paulo menos ausências), competência trabalhada × recebimento (deslocamento e dia configuráveis), reserva de tributos (%), reserva operacional, substituição pela receita realizada (≥ 50% do esperado), transferências previstas (neutras no consolidado), seis meses mensais, evolução diária e indicadores de cobertura. Os parâmetros (por exemplo R$ 100/h, 8 h, dia 10 do mês seguinte, 11%) continuam vindo da **configuração existente** (`PUT /monthly-plan/income-forecast`): nada foi fixado no código.

## Lacuna 1 — Receita inferida (sem configuração)

`IncomeInference` + `IncomeForecastLoader`. Só quando **não há configuração** (com configuração, ela prevalece, inclusive ajustes por competência):

- **Base:** mediana do faturamento operacional mensal da conta PJ nos últimos seis meses completos; exige ao menos **3 meses válidos** (senão não infere nada). Dia de recebimento = mediana do dia do maior recebimento de cada mês.
- **Excluídos:** rendimentos de aplicação, resgates, estornos, devoluções, juros, cashback, IOF e reembolsos (por descrição), devoluções bancárias confirmadas (origem), e entradas que espelham uma **saída de mesmo valor, até 3 dias, em outra conta** do mesmo orçamento (transferência interna).
- **Sinalização:** `integrated.incomeInferred`, `income.inferred`, hora/valor-hora nulos (nunca inventados) e os motivos de cobertura `IncomeForecastInferred` e `TaxReserveNotConfigured` (tributo não é inferido: reserva 0%), mantendo o mês **parcial**. Receita inferida nunca é apresentada como garantida.
- A receita realizada continua substituindo a projetada (mesma regra e mesma competência), sem duplicar.

## Lacuna 2 — Repasse PJ → PF projetado (`PjTransferPlanner`, `PjTransferProjection`)

Em **hoje** e em cada **data de recebimento previsto**, projeta **100%** do que a PJ pode ceder: o menor saldo projetado da PJ daqui até o fim do horizonte (mês atual + 5), menos a reserva de tributos (do mês e do anterior, quando não há obrigação tributária cadastrada) e a reserva operacional, em centavos inteiros (truncados).

- O saldo da PJ já reflete recebimentos, despesas pendentes, repasses **previstos** e os repasses projetados anteriores: nada é subtraído duas vezes, os compromissos até o próximo recebimento (e depois dele) estão cobertos, e **o repasse nunca consome reserva nem deixa a PJ negativa**.
- Um repasse **previsto** (ou já realizado) reduz o automático na mesma medida: a mesma disponibilidade nunca vira duas transferências.
- Saída na PJ e entrada na PF vêm do mesmo plano para o saldo diário e o mensal da Agenda, o planejamento de seis meses e a recuperação do limite; no consolidado o repasse é neutro e nunca é receita nem despesa.
- Horizonte fixo, independente do período consultado: a mesma data tem o mesmo repasse em qualquer tela.
- Sem saldo conhecido em algum dia (por exemplo, sem saldo inicial), não projeta repasse.
- `transfers.autoProjectedPjToPf` e `transfers.dependsOnInferredIncome` por mês; `TransferDependsOnInferredIncome` na cobertura. O "repasse sugerido" da PROJ-01 passa a ser o saldo residual depois do repasse projetado.

## Efeitos em testes e comportamento

Os testes da PROJ-01 que fixavam o saldo da PF com um repasse previsto, a reserva de tributos e a identidade do saldo da PJ foram atualizados: agora o repasse previsto substitui parte do automático (saldos inalterados) e o saldo antes do repasse é que independe da reserva. Mesma intenção, nova regra aprovada.

## Limitações

- A inferência depende de histórico de ao menos 3 meses e de descrições previsíveis; entradas não operacionais com descrição incomum podem entrar na mediana (ex.: a espelhada só é excluída se a saída existir no próprio orçamento).
- Sem configuração, o tributo não é reservado: a disponibilidade da PJ é otimista até o usuário configurar o percentual (sinalizado).
- A PF usada é a conta PF ativa primária (ou a primeira); a PJ, a conta de recebimento configurada ou a PJ com mais recebimentos operacionais.
- O repasse de "hoje" assume que a PJ cederia seu excedente imediatamente: é uma suposição de planejamento, não uma transferência.
- Em produção hoje não há configuração nem repasses previstos: a primeira leitura passa a mostrar receita e repasse inferidos, todos sinalizados. A configuração do usuário (R$ 100/h, 8 h, dia 10, 11%) só é aplicada por ele ou com autorização.

## Entrega 1 — Confiabilidade das receitas PJ e repasses (ajuste da PROJ-06)

**Conciliação por evidência (substitui a regra de 50%).** `IncomeForecastCalculator.RealizedReplacementRatio` foi removido. As entradas operacionais da conta de recebimento no mês do recebimento são separadas por `IncomeForecastCalculator.Classify`: só é *vinculada* a entrada cujo pagador (descrição normalizada) já apareceu nos seis meses anteriores da conta; as demais ficam *não identificadas* e nunca liquidam a competência. Rendimentos, estornos e devoluções não contam.

| Situação | Condição | Caixa projetado |
|---|---|---|
| `Forecast` | nada vinculado | esperado integral |
| `PartiallyReceived` | 0 < vinculado < esperado | só o residual |
| `Realized` | vinculado ≥ esperado (excedente preservado, `Excess`) | nada |
| `Dismissed` | descartada pelo usuário | nada |

Residual com data de recebimento anterior a hoje fica `Overdue`: continua identificado, mas **não** vira entrada de caixa hoje e nenhuma data nova é inventada. Cobertura parcial sinaliza `IncomeReceiptOverdue`, `IncomeReceiptUnidentified` (pode duplicar a previsão) e `IncomeReceiptExceedsForecast`. A reserva de tributos incide uma vez sobre o maior entre esperado e recebido.

**Associação ambígua.** `IncomeReceiptAmbiguous` indica que mais de uma competência disputa o mesmo recebimento: duas pagas no mesmo mês, ou uma anterior vencida. A vencida não disputa quando, no próprio mês de pagamento, entrou um valor não identificado que cobre o que falta (`ProbablyReceived`), como no primeiro recebimento de uma conta nova, ou quando nada entrou na conta atual e outra conta PJ já encerrada teve recebimento naquele mês. Ela continua sem liquidação.

**Repasse.** O gatilho é só o recebimento previsto que ainda projeta caixa (o antigo gatilho "hoje" foi removido). A janela de proteção vai do recebimento até a véspera do próximo recebimento esperado (sem próximo, até o fim do mês seguinte); o resultado de uma data não depende da extensão da consulta, e a leitura de dados passa um mês do horizonte para cobrir a janela do último repasse. A PJ nunca fica negativa nem consome reservas. Sem schema novo nem migration.

**Limitações.** O vínculo por pagador exige histórico (sem ele, nada é vinculado e a entrada é sinalizada). Tributo de receita inferida continua não configurado (sinalizado, não inventado).

## Revisão FINUX — reserva e conciliação por competência

- A partir do mês anterior à janela pedida, considerar recebimentos efetivos e, na projeção, o residual não liquidado que ainda tem entrada prevista. A soma é base para a reserva do mês seguinte. O contrato distingue a reserva estimada da baseada em recebimentos efetivos. Uma obrigação tributária existente para a competência evita a segunda retenção. Recorrências tributárias respeitam a frequência e o fim registrados.
- Projetar repasse na data de recebimento. Em cada dia da janela de proteção, reduzir do saldo PJ, já líquido de despesas e repasses, a reserva tributária daquele mês. O menor valor líquido determina a folga, da qual ainda se deduz a reserva operacional.
- A ponte em Visão Geral compara as bases do mesmo recorte, separa a diferença entre compras por competência e faturas por vencimento e expõe o residual. O total do Orçamento PF pode abranger mais contas que o caixa da conta principal.
- A comparação de compromissos no fluxo integrado abre uma nova janela de seis meses a partir do mês escolhido. Ela separa recorrências e demais pendências, dívidas, faturas e débitos pendentes. Cada mês abre o recorte PF correspondente na Agenda. Um débito coberto não é somado outra vez. Uma candidata ambígua fica fora do total e é sinalizada.
- A explicação de uma queda fora dos cartões e a classificação de cada débito exigem os registros do recorte auditado. Os testes usam dados sintéticos.

## Entrada que não é receita (categoria marcada)

Resgate de aplicação, crédito do cartão liberado para Pix e dinheiro emprestado recebido são entradas de caixa que não são receita. Uma categoria
**principal de receita** pode ser marcada como "não é receita" (`excluded_from_revenue`, botão "Não é receita" em Categorias); as subcategorias
seguem a principal.

- Regra única em `FinancialTransactionKpi`: o lançamento de entrada nessa categoria vira `NonRevenue` — fora de `Revenue`, sem abater despesa.
  Identidade: Revenue + NonRevenue − NetExpense = Entradas − Saídas.
- Contas: `income` e `totalInflows` continuam com o crédito inteiro; `revenue` o exclui e `nonRevenue` o informa. Agenda: fora de
  `realizedIncome`, em `realizedNonRevenue` e `totalInflows`. Visão Geral: fora de "Receitas recebidas", com a linha "+ R$ X de entradas que
  não são receita". Plano × Realizado e previsão da receita PJ também o excluem.
- Saldo diário e projeção mensal: a entrada soma como transferência recebida do dia (o saldo não muda; a receita do dia, sim).
- Classificação automática (`ResolveNonRevenue`, método `rule:non-revenue:v1`): movimento bancário de entrada com operação
  `RESGATE_APLIC_FINANCEIRA` ou descrição "Resgate…" vai para a subcategoria marcada com "resgate" no nome; "Crédito liberado para Pix…", para a
  com "pix"; sem subcategoria que combine, para a única principal marcada. Nenhuma ou mais de uma candidata: nada é adivinhado.
- O "Pix enviado com cartão" que acompanha o crédito continua despesa na categoria dele (é o gasto real).

## Repasse PJ → PF é receita da PF (decisão de 11/12/2026)

Regra única `TransferPerspective.IsPfIncome`: na perspectiva de UMA conta PF, a transferência recebida de uma conta PJ do orçamento é receita da PF.

- Conta PF sozinha: o repasse realizado entra em `realizedIncome` (Agenda, com `realizedPjRepasse` informativo), `income`/`revenue` de Contas
  (`pjRepasse` informativo, fora de `transfersReceived`), Plano × Realizado (receita realizada) e "Receitas recebidas" da Visão Geral (legenda
  "inclui R$ X de repasse da PJ", fora de `received`). O repasse previsto (transferência prevista PJ → PF e o projetado pela PROJ-06) é receita prevista.
- Saldo e caixa não mudam: o mesmo dinheiro sai de "transferência recebida" e entra em "receita". O fluxo de caixa da Visão Geral continua mostrando
  o repasse como a transferência que é.
- Consolidado: as duas pontas estão no conjunto, então o repasse segue transferência interna (a receita é a que entrou na PJ). Contas consolidado
  devolve o repasse a `internalTransfers`.
- Conta PJ: o repasse continua transferência enviada; não vira despesa.
- Substitui a decisão anterior do mesmo dia (repasse só destacado ao lado da receita).

## Fórmula do repasse projetado (decisão de 11/12/2026)

O repasse PJ → PF projetado no dia do recebimento passou a ser:

```
repasse = recebimento PJ previsto
        − imposto do mês (percentual configurado × recebimento PJ do mês anterior; zero se o tributo do mês já está lançado como despesa)
        − despesas da PJ no mês (realizadas e pendentes, ex.: Pronampe)
```

- O saldo que já estava na PJ fica na PJ. Antes, o repasse varria "tudo o que a PJ pode ceder" (menor saldo da janela − reserva tributária − reserva
  operacional). Como o pagamento do tributo não é projetado como saída, a reserva de um mês sobrava e era repassada no mês seguinte, superestimando a
  receita da PF em ~R$ 1.600–2.400/mês (jan/2027: 15.968,99 projetado contra 13.588,00 pela fórmula).
- Trava de segurança mantida: o repasse nunca passa do que a PJ pode ceder (menor saldo da janela, líquido da reserva tributária, menos a reserva
  operacional). Quando a trava limita, `limitedByBalance = true` e a Visão Geral diz isso.
- A explicação do repasse automático na Visão Geral mostra a fórmula: recebimento, imposto sobre o recebimento do mês anterior e despesas PJ do mês.
- Regra em `PjTransferPlanner.Plan`. As despesas por mês vêm do mesmo snapshot da PJ que dá o saldo (`PjTransferProjection`).

## DAS projetado como saída da PJ (decisão de 11/12/2026)

- O imposto do mês (percentual configurado × recebimento PJ do mês anterior) é projetado como **despesa pendente da conta PJ no dia 20**
  (`IncomeForecastView.TaxDueDate`), de hoje em diante. Nenhum lançamento real é criado.
- Mês com tributo já cadastrado (recorrência ou previsto) **ou já pago** (lançamento realizado de DAS/Simples/imposto na conta PJ) não tem reserva,
  então não recebe DAS projetado por cima. Nunca são contados os dois.
- Sem dupla dedução:
  - na fórmula do repasse, o DAS projetado não entra em "despesas PJ do mês", porque o imposto já é um termo próprio;
  - no planejador, um mês com DAS projetado não tem reserva tributária protegida: a saída já está na curva de saldo, e o DAS do mês seguinte
    (dia 20) é pago com o recebimento do próprio mês (dia 10), que a fórmula já desconta. Proteger a reserva de fevereiro em 01–09/02 cortava o
    repasse de janeiro para 12.081,58 em vez de 13.588,00;
  - a disponibilidade do fim do mês (`TaxHeldAtMonthEnd`) não desconta imposto quando o DAS do mês é projetado. Só desconta o do próprio mês quando ele venceu sem pagamento.
- O DAS pago por Pix chega do banco só com o favorecido ("Transferência enviada pelo Pix|MINISTERIO DA FAZENDA"). "MINISTERIO DA FAZENDA" e
  "RECEITA FEDERAL" contam como tributo, então o pagamento realizado substitui o projetado.
- Efeito: o saldo PJ projetado deixa de crescer com o imposto acumulado. O repasse para a PF não muda.

## Tributos pagos saem da reserva de 11% (decisão de 12/12/2026)

A reserva de 11% cobre todos os tributos da PJ do mês (DAS, INSS etc.). Tributo pago ou cadastrado **sai da reserva**; nunca é somado a ela.

- `IncomeForecastView.TaxPaidByMonth`: tributos da conta PJ no mês. Conta os lançamentos realizados do mês inteiro, mais os previstos e as
  ocorrências de recorrências de hoje em diante. O reconhecimento é pela descrição: DAS, Simples, imposto, DARF… e o favorecido do Pix ("MINISTERIO DA FAZENDA").
- A reserva não é mais zerada no mês com tributo. Projetado como saída = `TaxRemainingFor` = max(0, reserva − pagos), no dia 20 ou hoje, se o
  dia 20 passou. Mês passado não projeta.
- Repasse: imposto = `TaxChargedFor` = max(reserva, pagos). As despesas PJ do mês excluem os tributos (o projetado e os pagos), para nada ser descontado duas vezes.
  Pagar o DAS não muda o repasse.
- A tela mostra a reserva com "pago/cadastrado" e o restante previsto.
