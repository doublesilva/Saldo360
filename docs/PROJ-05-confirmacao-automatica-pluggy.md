# PROJ-05 — Confirmação automática do valor real pelo banco (Pluggy)

Aplica a [Diretriz de automação](DIRETRIZ-AUTOMACAO.md): o valor que o banco informa para uma despesa fixa vira o valor confirmado da competência **sem ação do usuário**, quando a associação é segura. Reaproveita a PROJ-04 (exceção de competência + `ConfirmedAmount`) e o conciliador de despesas fixas; não há outro motor de cálculo.

## Fluxo

1. Sincronização Pluggy importa e aplica as movimentações (`PluggyPostingEngine`).
2. **`PendingBankConfirmationProcessor`** (novo passo, antes do conciliador): classifica os débitos pendentes contra as obrigações de despesas fixas e grava `ConfirmedAmount` na previsão da competência com origem e transação bancária.
3. `FixedObligationReconciler`: quando a transação de referência é efetivada, quita a obrigação **por vínculo** (evidência mais forte que descrição + valor). Sem despesa nova: a movimentação já existe, só a linha de vínculo é gravada.

Nada disso roda em produção até a próxima sincronização que o usuário autorizar (o código só entra no deploy).

## Regras de associação (`PendingBankMatcher`)

Sempre par **único** nos dois sentidos, na mesma conta.

| Regra | Evidência | Exemplo |
|---|---|---|
| `SafeMatcher` | A correspondência segura já existente (`FixedObligationMatcher`: descrição compatível, janela de datas, valor esperado ou estimado) | "Conta de luz" estimada × "CONTA DE LUZ" |
| `RecurrenceHistory` | A descrição bancária repete a de uma competência anterior **da mesma recorrência**: paga e conciliada, ou (evidência do período anterior) a movimentação efetivada do mês anterior que a cobriu mesmo sem conciliação, com par único por conta, data (±3 dias) e valor (±5% do valor-base); até 3 dias da data esperada; valor até 5% de diferença; nenhuma outra obrigação plausível disputa o débito; nenhum outro débito com a mesma evidência | Crediário Solar × "SAIDA CREDIARIO AUTOM" (outubro: "Saída CREDIARIO AUTOM", R$ 748,31, nunca conciliada) |

O matcher existente **não foi flexibilizado**: valor igual ou descrição genérica isolados continuam sem associar. A regra histórica é o aprendizado das exceções: o que o banco escreveu quando a obrigação foi paga é a evidência. Sem histórico, nada é associado.

## Baixa do débito automático efetivado

No reprocessamento e na aplicação de uma sincronização, o conciliador revê as obrigações dos últimos 95 dias contra os lançamentos bancários já efetivados. A regra para débito automático variável exige a mesma conta, uma obrigação recorrente e um par único nos dois sentidos. Serve para Vivo com a assinatura bancária já identificada e para outros fornecedores quando a descrição bancária indica débito automático e compartilha o nome e o identificador estável da obrigação.

A seção `Pluggy:AutomaticDebitSettlement` aceita `DateToleranceDays` (padrão 15 dias para cada lado) e `AmountTolerancePercent` (padrão 20% sobre a previsão). Essas tolerâncias valem para a nova regra de baixa. As regras anteriores de valor exato, estimativa e série histórica continuam disponíveis. O pagamento mantém o valor e a data do banco, a previsão mantém seu valor original e a categoria do compromisso pode preencher um lançamento ainda sem categoria e sem edição manual. Um vínculo existente não é substituído.

## Origem, rastreabilidade e proteção

- `financial_planned_transactions`: `amount_confirmation_source` (`Manual`, `PluggyAuto`, `ManualLink`; nulo com valor confirmado = `Manual` da PROJ-04), `amount_source_transaction_id` (referência à transação bancária, sem FK de propósito para o reset do workspace) e `amount_confirmed_by_user_id` nulo na confirmação automática.
- `financial_amount_confirmation_events` (somente acréscimo): `Confirmed`, `Updated` (valor corrigido, valores anterior e novo), `SourceReplaced`, `Reverted` e `Ambiguous` (diagnóstico).
- Confirmação **manual** e **vínculo manual** nunca são sobrescritos nem revertidos por sincronização. O valor-base da recorrência e as outras competências nunca mudam.
- Idempotência: mesmo valor, origem e transação = nenhuma escrita nem evento. Passadas concorrentes se serializam por lock consultivo do workspace + lock da recorrência.

## Ciclo da fonte bancária

| Situação da transação de referência | Efeito |
|---|---|
| Pendente com valor alterado | Atualiza a confirmação automática e registra `Updated` |
| Pendente → efetivada (mesmo id) | Preserva o valor confirmado; o conciliador quita por vínculo |
| Ausente em uma coleta | Nada (ausência temporária) |
| Ausente em ≥ 3 coletas e há ≥ 48 h | Fonte definitivamente invalidada: reverte ao projetado (`Reverted`) |
| Invalidada e há uma efetivada equivalente única (mesma conta, ±3 dias, ±5% do valor) | Troca a referência bancária (`SourceReplaced`; `Updated` se o valor mudou) |

Uma movimentação pendente **informa o valor, não comprova pagamento**: a obrigação segue pendente até o pagamento efetivado.

## Ambiguidade e vínculo manual (exceção)

Débito com candidatos mas sem par seguro **não é associado** (e continua fora do saldo pelo PendingBank). O processador registra um `Ambiguous` (uma vez por situação) com o impacto, os candidatos e o que falta (`NoHistoryEvidence`, `MultipleCandidates`, `DescriptionIncompatible`), para evoluir as regras.

Como último recurso, o usuário pode vincular na Agenda ("Vincular agendamento do banco"): `GET …/recurrences/{id}/competences/{yyyy-MM}/bank-candidates` e `POST …/bank-link` `{ "transactionId" }`. O valor do banco passa a valer na competência **sem segunda confirmação** (`ManualLink`). "Confirmar valor real" fica só para competências sem fonte bancária.

## Competência fechada "a revisar": quitação manual

O vínculo bancário acima só vale para competência aberta. Em mês **fechado**, a ocorrência sem pagamento vinculado fica "a revisar" (nunca dívida vencida), e o conciliador só a quita com descrição compatível e valor exato. Quando o pagamento foi feito com atraso, juros ou descrição diferente do banco (ex.: PRONAMPE pago como "Pagamento efetuado ITAUBANCO" R$ 1.906,44 em vez de R$ 1.900,00), o usuário escolhe na Agenda ("Marcar como paga") a movimentação que pagou:

- `GET …/recurrences/{id}/competences/{yyyy-MM}/review-candidates`: débitos importados de qualquer conta do orçamento (os da conta da despesa primeiro, com o nome da conta), porque a recorrência guarda só a conta atual e um mês fechado pode ter sido pago pela anterior; na janela do conciliador (10 dias antes a 20 depois do vencimento), a até 10% do valor e ainda sem vínculo com outra obrigação ou previsão.
- `POST …/settle` `{ "transactionId" }`: grava só a linha de vínculo (`financial_obligation_settlements`, origem `Manual`). A movimentação, o valor-base e as outras competências não mudam; nenhuma despesa é criada. 204; 400 para mês aberto ou movimentação incompatível; 409 se a competência já está paga ou tem previsão própria (que se quita pela previsão).
- `POST …/unsettle`: desfaz (remoção lógica); a competência volta a "a revisar" e o conciliador nunca refaz o mesmo par.

## Fonte única dos cálculos

O valor persistido é lido por todos os consumidores da PROJ-04 (Agenda, orçamento, planejamento de seis meses, saldo projetado, recuperação do limite). `PendingBankCoverage` trata o débito referenciado por uma obrigação como `Covered`: não soma de novo.

## Migration `AddPluggyAmountConfirmation`

Aditiva: duas colunas nulas, tabela `financial_amount_confirmation_events` e dois índices. Recria `ck_financial_planned_transactions_confirmed_triple` (relaxada: a confirmação automática não tem usuário). Nenhuma linha existente é alterada.

## Limitações

- A regra histórica usa a competência anterior paga e conciliada ou, na falta dela, a movimentação efetivada única do mês anterior (evidência do período anterior). Sem nenhuma das duas, o débito fica ambíguo com diagnóstico registrado. A ASTTI continua ambígua enquanto o débito pendente vier só como "boleto DDA PAG TIT": o valor confirmado seria igual ao base (sem efeito financeiro) e, ao efetivar, a descrição traz "ASTTI" e a conciliação existente associa sozinha.
- Horizonte de 3 meses a partir do mês corrente; recorrências de cartão e as detectadas pelo Pluggy ficam de fora.
- A confirmação automática cria a exceção de competência quando ela não existe; o criador registrado é o dono do workspace (o responsável pela confirmação fica nulo, e a origem `PluggyAuto` é o rastro).
- Não há tela para consultar os diagnósticos `Ambiguous` nem desvincular um vínculo manual (corrige-se vinculando outra transação).
- Os limites de ausência definitiva (3 coletas e 48 h) são conservadores e precisam de ajuste com o comportamento real da Pluggy.
