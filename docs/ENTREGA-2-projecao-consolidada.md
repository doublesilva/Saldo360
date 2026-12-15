# Entrega 2 — Projeção financeira mensal consolidada (Atual e Tetos)

`GET /api/financial-workspaces/{id}/monthly-plan/projection?from=yyyy-MM&months=1..36` — somente leitura (a provisão de alimentação, abaixo, traz uma migration aditiva). Não há motor paralelo: a projeção compõe a visão integrada (Agenda → projeção mensal → receita PJ e repasse da Entrega 1 → cartões → cheque especial) e acrescenta o cenário Tetos.

## Consistência

- Uma data de referência por consulta; saldo inicial do primeiro mês vem da Agenda, que acumula desde a âncora bancária (consulta que começa em mês futuro não recomeça do zero).
- Repasse PJ → PF usa janela de proteção determinística (Entrega 1); o horizonte do repasse acompanha a consulta, mas o resultado de uma data não depende dele. Testes de API comparam 6, 13 e 24 meses.
- `saldoFinal = saldoInicial + entradas − saídas`; o fechamento de um mês é a abertura do seguinte.

## Cenários

- **Current:** o que a Agenda já conhece (previsto, recorrências, parcelas, faturas, receita PJ e repasse).
- **Ceilings:** parte do Atual e, por competência, `complemento = max(0, teto − consumo)`. Consumo acima do teto é preservado e sinalizado (`CardsCeilingExceeded`, `OutsideCardsCeilingExceeded`). Tetos: meta de "Todos os cartões" e meta total do orçamento; fora dos cartões = total − cartões (sem schema novo). Sem metas definidas, nada é complementado (`CeilingTargetsNotDefined`), nunca meta zero.
- **Caixa × orçamento:** o complemento de cartões entra no orçamento na competência da fatura, mas só reduz o saldo no mês do vencimento da fatura (ou no mês seguinte quando não há fatura conhecida); o de fora dos cartões reduz o saldo no próprio mês. O efeito é acumulado nos saldos posteriores.

## Cheque especial

`usado = max(0, −saldo)`; `disponível = max(0, limite − usado)`; recuperação mensal = uso na abertura − uso no fechamento (pode ser negativa); acumulada = uso na abertura do primeiro mês consultado − uso no fechamento. Saldo positivo aparece à parte (`positiveBalance`): de −3.000 para +2.000 a recuperação é 3.000.

## Provisão de alimentação (parâmetro do orçamento)

Tabela `financial_food_provisions` (migration `AddFoodProvision`, aditiva): linha padrão do orçamento (valor mensal, inicialmente R$ 2.000, e categorias alimentares **por identificador**) e linhas de ajuste por competência. API: `GET|PUT monthly-plan/food-provision`, `PUT|DELETE monthly-plan/food-provision/months/{yyyy-MM}`.

- Sem categorias configuradas, usam-se as categorias de despesa cujo nome contém "aliment" (sinal `FoodCategoriesInferred`); sem nenhuma, a provisão não é aplicada (`FoodProvisionCategoriesNotConfigured`).
- Estimativa = `max(0, provisão − alimentação já reconhecida nas faturas da competência)` (parcelas ativas de compras com categoria alimentar). Vale do mês corrente em diante, entra no consumo de cartões da competência e reduz o saldo só no vencimento da fatura.
- Está dentro do teto de cartões: no cenário Tetos o complemento é calculado depois da alimentação, então o caixa total até o teto nunca soma os dois.
- Limitação: compras pendentes do Pluggy ainda sem categoria não contam como reconhecidas (a estimativa pode ficar maior que o necessário; sinal `FoodKnownFromCategorizedPurchasesOnly`).

## Juros e IOF

Encargos já lançados pelo Pluggy seguem nos movimentos. Nenhuma taxa futura é inventada: sem a taxa cadastrada na conta PF, mês com abertura ou fechamento negativo recebe o sinal `OverdraftChargesNotEstimated` (e a nota geral da projeção), logo não é "completo".

Com **taxa (% ao mês) e dia do débito dos juros** cadastrados em Contas, os encargos entram como despesa prevista (`OverdraftChargeProjection`), dia a dia sobre o saldo da própria conta:

- Juros: limite usado × taxa ÷ 30 por dia, do dia do débito de um mês à véspera do mesmo dia no seguinte; débito em dia não útil vai para o próximo dia útil.
- IOF: 0,0082% ao dia sobre o limite usado mais 0,38% de cada aumento do uso, do mês civil, debitado no 2º dia útil do mês seguinte.
- O encargo estimado reduz o saldo dos dias seguintes e aumenta os próximos encargos.
- Sem contagem dupla: débito já lançado, agendado no banco ou previsto pelo usuário ("juros", exceto mora/multa; "IOF") tira a estimativa do mesmo ciclo. Vencida e sem débito reconhecido, a estimativa espera 7 dias e sai.
- Nunca vira lançamento. Aparece como "estimativa" na Agenda, no cheque especial da Visão Geral e no detalhamento do orçamento.
- Limitações: dias sem juros oferecidos pelo banco não são modelados (a estimativa pode ficar alta em meses com poucos dias negativos) e o cenário Tetos não soma o custo do uso adicional do limite.

## Cartões além de 12 meses

Origem: cobranças recorrentes detectadas eram projetadas por 7 meses (`CardProjectionRepository`) e o endpoint de obrigações de cartão limitava 12 meses. Agora a recorrência vai até 37 meses (recortada pelo período pedido) e o endpoint aceita até 36. Parcelas conhecidas já eram projetadas até o fim da cadeia; compras futuras nunca são inventadas.

## Limitações conhecidas

- Sem interface nesta entrega.

## Provisão de consumo nos cartões (dez/2026)

Com a provisão mensal **configurada** (`PUT /monthly-plan/food-provision`, ajuste por mês em `/food-provision/months/{yyyy-MM}`), ela deixa de ser só um complemento do cenário e entra no motor de faturas (`CardProjectionEngine`), que alimenta agenda, saldo projetado, Visão Geral, Plano × Realizado e o módulo de cartões:

- **Valor por competência** = provisão configurada − compras novas da competência (à vista e 1ª parcela, lançadas ou pendentes no banco) de **todos** os cartões pagos por conta PF. Parcelas antigas (2ª em diante), compras de natureza fixa (assinaturas) e financiamento de fatura não abatem. Nunca negativa.
- **Cartão que carrega**: o pago pela PF, não arquivado, com maior gasto nas faturas vencidas nos últimos 3 meses. A provisão cai numa fatura só por competência.
- **Só fatura aberta ou futura**: ciclo já encerrado (fechado pelo banco ou aguardando o total) não recebe provisão.
- Entra como componente **estimado** (ocorrência `ConsumptionProvision`, campo `Provision` da fatura). Numa fatura aberta com total corrente do banco, soma-se a esse total (que ainda não tem o consumo futuro) e continua estimativa no consumo.
- Sem configuração gravada, nada é provisionado. Com a provisão nos cartões, a reserva alimentar do cenário e do controle do orçamento não é somada de novo (nota `ConsumptionProvisionInCards`).
