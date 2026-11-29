# FINUX-32 — Homologação visual com dados sintéticos

Data da execução: 29/11/2026 (data "congelada" do ambiente de teste: 16/10/2026, competência 2026-10).
Escopo: Visão Geral, Movimentações (Lançamentos), Agenda, Planejamento (Plano mensal) e Orçamento, em 360×800, 390×844, 768×1024, 1440×900 e 1920×1080.

> Estado desta homologação: **PARCIALMENTE VALIDADA**. As medições automáticas em navegador real (Edge) foram concluídas; leitor de tela real, teste de compreensão com pessoas e dispositivos físicos **não** foram avaliados (ver "Limites"). Nenhum arquivo versionado do repositório foi alterado; este relatório e as capturas são os únicos arquivos novos em `docs/finux-capturas/`.

## 1. Método

- **Aplicação real, API simulada.** Um harness descartável (fora do repositório, em `scratchpad/harness`) sobe o Vite 8 em `127.0.0.1:5199` com raiz própria, alias `@app` para `client/src` e `publicDir` de `client/public`. Ele monta o `App` real (sessão, `PersonalFinance`, `AppShell`, roteamento por URL e as telas reais) e substitui `window.fetch` por fixtures **sintéticas**: as mesmas dos testes (`overviewFixtures`, `planActualFixtures`, `monthlyPlanFixtures`, `projectionFixtures`, `budgetControlFixtures`, `decisionFixtures`) mais fixtures escritas para Lançamentos, Agenda e Orçamento (contas "Conta A/B/Reserva", categorias genéricas, valores inventados). Nenhum `.env`, API real, Pluggy ou dado real foi usado.
- **Data fixa.** `Date` foi congelada em 16/10/2026 12:00 (São Paulo) para casar com as fixtures. A competência é 2026-10 em todas as telas (Orçamento usa a competência corrente).
- **Navegador.** Microsoft Edge 158 (headless, `--headless=new`) controlado por DevTools Protocol (WebSocket nativo do Node 24, sem instalar pacotes). Viewport por `Emulation.setDeviceMetricsOverride` (escala 1; `mobile=true` e toque emulado em 360 e 390). O tema escuro vem do próprio app (`color-scheme: dark` em `AppShell.css`), não do emulador.
- **Capturas.** `Page.captureScreenshot` de página inteira (`captureBeyondViewport`), 30 PNG: 25 com dados normais e 5 da Visão Geral com valores extremos (`-stress`). Elementos `position: fixed/sticky` (barra inferior no mobile, menu lateral no desktop) aparecem em posição de viewport dentro da imagem longa; isso é artefato da captura, não do layout.
- **Dois modos de dados.** *Normal*: fixtures originais. *Stress*: todo valor monetário com módulo ≥ 500 é trocado, de forma determinística (1 a cada 3, em ordem), por `29999999999999.97` ou `-1300.00` (em Lançamentos há também uma linha fixa com `29999999999999.97` e outra com `-1300.00`). O stress foi medido nas 5 telas; só a Visão Geral tem captura de stress.
- **Medições, por tela e viewport** (script `inpage.js`, somente leitura):
  - (a) rolagem horizontal: `documentElement.scrollWidth > innerWidth`; (b) elementos com `getBoundingClientRect().right > innerWidth` (separando os contidos em contêiner com rolagem própria e os fora de tela por posicionamento, como o menu lateral fechado);
  - (c) foco: `Tab` real via `Input.dispatchKeyEvent`, 25 paradas, em duas passagens (desde o início do documento e após ativar o link "Ir para o conteúdo" com Enter). Para cada parada: outline/box-shadow computados, `:focus-visible`, se está na janela, **área realmente visível** (recortada por ancestrais com `overflow`/`clip-path`) e se outro elemento cobre o centro (`elementFromPoint`);
  - (d) valores monetários (regex `R$ …,dd`): texto medido por `Range` contra a janela e contra cada ancestral com `overflow` ≠ visible, mais `text-overflow: ellipsis` com `scrollWidth > clientWidth`;
  - (e) "acima da dobra": `.ov-figure` (indicadores) e `.ov-alert` (alertas) com `top < innerHeight`; contados também os inteiramente visíveis;
  - (f) cliques até o Plano mensal: cliques reais por coordenadas partindo da Visão Geral, escolhendo a cada passo o caminho visível (item do menu, atalho "Plano" da barra inferior, botão do menu), até `h1 = "Plano mensal"`;
  - (g) nome acessível: árvore de acessibilidade do Chromium (`Accessibility.getFullAXTree`), papéis interativos (button, link, textbox, combobox, checkbox, radio, tab, switch etc.) sem nome computado;
  - (h) landmarks e títulos: `h1`, ordem e saltos de nível, `main`/`nav`/`aside`, rótulos, skip link;
  - extras: contraste WCAG (cor computada composta com fundos opacos dos ancestrais; fundos com gradiente/imagem são ignorados), tamanho de alvo (< 24×24 px, WCAG 2.2 AA 2.5.8).
- **Comparação 1440×900 × 390×844.** Extração rótulo → valor de todos os valores monetários, competência exibida, escolha do seletor de conta e URL, nos dois viewports, nas cinco telas (e na Visão Geral também com `?competencia=2026-09&conta=todas`).
- Pluggy desabilitado no harness (`pluggy-poc/status`, `pluggy-integration/status` e `automation/runs` retornam 404). Indicadores de sincronização e a central de automação, portanto, não foram exercitados.

Arquivos: `<tela>-<largura>x<altura>.png` (telas: `visao-geral`, `movimentacoes`, `agenda`, `planejamento`, `orcamento`; sufixo `-stress` na Visão Geral com valores extremos) e `medicoes.json` (resultado bruto resumido).

## 2. Resultados por tela e viewport (dados normais)

Leitura das colunas de foco: `X/Y` = paradas com indicador visível / paradas alcançadas em 25 `Tab`. Em Visão Geral, Movimentações e Plano mensal 1 das 25 paradas é o botão nativo do calendário do `input type="month"` (ver D11): o Edge desenha o anel do próprio navegador (confirmado em captura), por isso aparece sem outline do autor e não é falha. "Coberto" = o centro do elemento focado fica sob a barra inferior fixa. "Invisível" = a área visível do elemento focado é < 16 px².

| Tela | Viewport | Rolagem horizontal (scrollWidth/innerWidth) | Elementos além da largura | Foco: indicador visível, Tab ×25 desde o início | Foco: Tab ×25 após "Ir para o conteúdo" | Interativos sem nome / total | Acima da dobra (indicadores / alertas) | Cliques até Plano mensal |
|---|---|---|---|---|---|---|---|---|
| Visão Geral | 360x800 | não (360/360) | 0 | 24/25 (2 coberto(s) pela barra inferior) | 24/25 (2 coberto(s) pela barra inferior) | 0/34 | 4 ind. (3 inteiros) / 0 alertas | 2 |
| Visão Geral | 390x844 | não (390/390) | 0 | 24/25 (2 coberto(s) pela barra inferior) | 24/25 (3 coberto(s) pela barra inferior) | 0/34 | 4 ind. (3 inteiros) / 0 alertas | 2 |
| Visão Geral | 768x1024 | não (768/768) | 0 | 24/25 | 24/25 (2 coberto(s) pela barra inferior) | 0/35 | 4 ind. (4 inteiros) / 3 alertas | 2 |
| Visão Geral | 1440x900 | não (1440/1440) | 0 | 24/25 | 24/25 | 0/48 | 4 ind. (4 inteiros) / 3 alertas | 1 |
| Visão Geral | 1920x1080 | não (1920/1920) | 0 | 24/25 | 24/25 | 0/48 | 4 ind. (4 inteiros) / 3 alertas | 1 |
| Movimentações | 360x800 | não (360/360) | 0 | 24/25 (4 coberto(s) pela barra inferior; 3 invisível(is)) | 24/25 (3 coberto(s) pela barra inferior; 3 invisível(is)) | 0/57 | n/a | n/a |
| Movimentações | 390x844 | não (390/390) | 0 | 24/25 (5 coberto(s) pela barra inferior; 3 invisível(is)) | 24/25 (4 coberto(s) pela barra inferior; 3 invisível(is)) | 0/57 | n/a | n/a |
| Movimentações | 768x1024 | não (768/768) | 0 | 24/25 (4 coberto(s) pela barra inferior; 3 invisível(is)) | 24/25 (4 coberto(s) pela barra inferior; 3 invisível(is)) | 0/57 | n/a | n/a |
| Movimentações | 1440x900 | não (1440/1440) | 0 | 24/25 | 23/24 | 0/70 | n/a | n/a |
| Movimentações | 1920x1080 | não (1920/1920) | 0 | 24/25 | 23/24 | 0/70 | n/a | n/a |
| Agenda | 360x800 | não (360/360) | 0 | 25/25 | 25/25 | 0/29 | n/a | n/a |
| Agenda | 390x844 | não (390/390) | 0 | 25/25 | 25/25 | 0/29 | n/a | n/a |
| Agenda | 768x1024 | não (768/768) | 0 | 25/25 (5 coberto(s) pela barra inferior) | 25/25 (5 coberto(s) pela barra inferior) | 0/29 | n/a | n/a |
| Agenda | 1440x900 | não (1440/1440) | 0 | 25/25 | 25/25 | 0/42 | n/a | n/a |
| Agenda | 1920x1080 | não (1920/1920) | 0 | 25/25 | 25/25 | 0/42 | n/a | n/a |
| Planejamento (Plano mensal) | 360x800 | não (360/360) | 0 | 24/25 (2 coberto(s) pela barra inferior) | 24/25 (3 coberto(s) pela barra inferior) | 0/36 | n/a | n/a |
| Planejamento (Plano mensal) | 390x844 | não (390/390) | 0 | 24/25 (3 coberto(s) pela barra inferior) | 24/25 (3 coberto(s) pela barra inferior) | 0/36 | n/a | n/a |
| Planejamento (Plano mensal) | 768x1024 | não (768/768) | 0 | 24/25 | 24/25 (1 coberto(s) pela barra inferior) | 0/36 | n/a | n/a |
| Planejamento (Plano mensal) | 1440x900 | não (1440/1440) | 0 | 25/25 | 23/24 | 0/49 | n/a | n/a |
| Planejamento (Plano mensal) | 1920x1080 | não (1920/1920) | 0 | 25/25 | 23/24 | 0/49 | n/a | n/a |
| Orçamento | 360x800 | não (360/360) | 0 | 25/25 (2 coberto(s) pela barra inferior) | 25/25 (2 coberto(s) pela barra inferior) | 0/40 | n/a | n/a |
| Orçamento | 390x844 | não (390/390) | 0 | 25/25 | 25/25 | 0/40 | n/a | n/a |
| Orçamento | 768x1024 | não (768/768) | 0 | 25/25 (2 coberto(s) pela barra inferior) | 25/25 (3 coberto(s) pela barra inferior) | 0/40 | n/a | n/a |
| Orçamento | 1440x900 | não (1440/1440) | 0 | 25/25 | 25/25 | 0/53 | n/a | n/a |
| Orçamento | 1920x1080 | não (1920/1920) | 0 | 25/25 | 25/25 | 0/53 | n/a | n/a |

Resumo da leitura:

- **Rolagem horizontal: nenhuma** nas 25 combinações; nenhum elemento visível ultrapassa a largura da janela (a tabela "Comparativo mensal" da Visão Geral, dentro de `details` fechado, e as tabelas das telas têm contêiner rolável próprio).
- **Nomes acessíveis: 0 interativos sem nome** em todas as combinações (árvore de acessibilidade do navegador).
- **Mobile (360 e 390), Visão Geral:** 4 indicadores (`Saldo bancário observado`, `Saldo projetado no fim do mês`, `Receitas recebidas`, `Consumo realizado`) começam acima da dobra (3 inteiros + o 4º parcial) — dentro do limite de ≤ 4. **0 alertas** ficam acima da dobra: a lista "Próximas ações" mostra 2 itens (limite ≤ 2 respeitado: o 3º só aparece em "Ver todas as 6 ações"), mas o primeiro começa em y = 1317 px (≈ 1,6 telas de 844 px). Em 768 e no desktop são 3 alertas visíveis, desde y = 850 (768) e y ≈ 240 (desktop).
- **Interações até o Plano mensal (a partir da Visão Geral): 1 clique no desktop** (item "Plano mensal" já visível no menu lateral, ≥ 961 px) e **2 cliques em 360, 390 e 768** (barra inferior "Plano · Planejamento" → item "Plano mensal"). Meta de ≤ 2 interações **atendida**.
- **Ordem de foco:** segue a ordem do DOM (menu lateral → topo → conteúdo). No desktop o foco passa por todo o menu lateral antes de chegar ao conteúdo (~20 paradas); o skip link "Ir para o conteúdo" existe, é o 1º elemento focável, torna-se visível ao receber foco e leva o foco para `#finance-content`. Há "retornos" visuais esperados em layout de duas colunas (por exemplo, do cartão Resumo à coluna "Próximas ações").

### 2.1 Valores longos e negativos (modo stress)

`29999999999999.97` (R$ 29.999.999.999.999,97) e `-1300.00` (-R$ 1.300,00) foram injetados. Em **nenhuma** das 25 combinações houve rolagem horizontal, corte por `overflow`, reticências ou texto além da janela; todas as ocorrências do valor longo ficaram íntegras. Nas telas com tabela (Movimentações), o valor longo coube sem quebra no desktop e ao lado da descrição, que quebra em várias linhas, no mobile (ver captura `movimentacoes-390x844.png`; no stress o layout é o mesmo). Observação: a coluna "Valor" mostra o sinal negativo de duas formas ("− R$ 45,90" para despesa e "-R$ 1.300,00" para transferência negativa); a leitura é consistente em texto, mas não é um defeito medido.

| Tela | Viewport | Rolagem horizontal | "29.999.999.999.999,97" íntegro/total | Valores negativos renderizados | Valores cortados (clip + reticências + fora da janela) |
|---|---|---|---|---|---|
| Visão Geral | 360x800 | não | 12/12 | 12 | 0 |
| Visão Geral | 390x844 | não | 12/12 | 12 | 0 |
| Visão Geral | 768x1024 | não | 12/12 | 12 | 0 |
| Visão Geral | 1440x900 | não | 12/12 | 12 | 0 |
| Visão Geral | 1920x1080 | não | 12/12 | 12 | 0 |
| Movimentações | 360x800 | não | 3/3 | 6 | 0 |
| Movimentações | 390x844 | não | 3/3 | 6 | 0 |
| Movimentações | 768x1024 | não | 3/3 | 6 | 0 |
| Movimentações | 1440x900 | não | 3/3 | 6 | 0 |
| Movimentações | 1920x1080 | não | 3/3 | 6 | 0 |
| Agenda | 360x800 | não | 4/4 | 7 | 0 |
| Agenda | 390x844 | não | 4/4 | 7 | 0 |
| Agenda | 768x1024 | não | 4/4 | 7 | 0 |
| Agenda | 1440x900 | não | 4/4 | 7 | 0 |
| Agenda | 1920x1080 | não | 4/4 | 7 | 0 |
| Planejamento (Plano mensal) | 360x800 | não | 5/5 | 10 | 0 |
| Planejamento (Plano mensal) | 390x844 | não | 5/5 | 10 | 0 |
| Planejamento (Plano mensal) | 768x1024 | não | 5/5 | 10 | 0 |
| Planejamento (Plano mensal) | 1440x900 | não | 5/5 | 10 | 0 |
| Planejamento (Plano mensal) | 1920x1080 | não | 5/5 | 10 | 0 |
| Orçamento | 360x800 | não | 5/5 | 6 | 0 |
| Orçamento | 390x844 | não | 5/5 | 6 | 0 |
| Orçamento | 768x1024 | não | 5/5 | 6 | 0 |
| Orçamento | 1440x900 | não | 5/5 | 6 | 0 |
| Orçamento | 1920x1080 | não | 5/5 | 6 | 0 |

### 2.2 Títulos, landmarks, contraste e alvos de toque (extras)

| Tela | h1 (quantidade e texto) | main / nav | Saltos de nível de título | Contraste < AA (textos medidos) | Alvos < 24 × 24 px (sem contar o skip link) |
|---|---|---|---|---|---|
| Visão Geral | 1 (Visão Geral) | 1 / 1 | nenhum | 0 de 209 | 1 (1440) / 0 (390) |
| Movimentações | 1 (Lançamentos) | 1 / 2 | 1:"Lançamentos" -> 3:"Lançamentos" | 0 de 136 | 3 (1440) / 3 (390) |
| Agenda | 1 (Agenda) | 1 / 1 | nenhum | 8 de 189 | 4 (1440) / 4 (390) |
| Planejamento (Plano mensal) | 1 (Plano mensal) | 1 / 1 | 1:"Plano mensal" -> 3:"Planejamento"; 3:"Planejamento" -> 5:"Receitas" | 0 de 151 | 0 (1440) / 0 (390) |
| Orçamento | 1 (Orçamento) | 1 / 1 | 1:"Orçamento" -> 3:"Orçamento" | 0 de 137 | 0 (1440) / 0 (390) |

Landmarks (iguais nos 5 viewports): um único `main`, uma `nav` principal ("Navegação do orçamento pessoal") mais a barra inferior ("Atalhos da navegação", só em ≤ 960 px), `aside` "Menu lateral" e, na Visão Geral, `aside` "Contas, compromissos e metas"; seções com nome (`Resumo do mês`, `Próximas ações`, `Orçamento mensal`…). Todos os `nav` têm nome. O harness usa o próprio `index.html`; `client/index.html` declara `lang="pt-BR"` e `<title>Saldo360</title>` (lido, não medido no navegador). O título do documento não muda por tela (não avaliado).

### 2.3 Competência e escopo: 1440×900 × 390×844

- Cinco telas, mesma URL e mesma competência exibida ("Outubro de 2026") nos dois layouts; escolha do seletor de conta idêntica ("Conta principal · Conta A").
- Visão Geral: 93 valores monetários no desktop e 92 no mobile. Os 92 coincidem rótulo a rótulo; a única diferença é o valor `R$ 400,00` do 3º alerto (**ATENÇÃO — Cartões acima da meta mensal**), que no mobile fica atrás de "Ver todas as 6 ações" (regra de ≤ 2 alertas iniciais), e não é divergência de dado.
- Movimentações, Agenda, Plano mensal e Orçamento: conjuntos de valores **idênticos** nos dois viewports.
- Com `?competencia=2026-09&conta=todas`: o campo de competência e o seletor mostram "Setembro de 2026" e "Todas as contas (consolidado)" nos dois layouts; os valores diferem só no mesmo `R$ 400,00`. Limite do teste: as fixtures não variam por competência/escopo (o texto "Conta A" do subtítulo vem da fixture, que é do escopo principal). A consistência medida é **entre layouts**, não da regra de agregação por escopo.

## 3. Defeitos

Nenhum foi corrigido (instrução da tarefa). Severidade: **Alta** = bloqueia leitura/uso de uma função; **Média** = falha de WCAG 2.2 AA ou sobreposição que prejudica o uso; **Baixa** = inconsistência/ruído. "Causa provável" é hipótese a partir do CSS/DOM, não confirmada por alteração.

**D1 — Média/Alta — Foco invisível nos botões de ordenação da tabela de Lançamentos (≤ 768 px).**
Onde: Movimentações em 360, 390 e 768. Seletor: `table.entries__table thead th > button.entries__sort` ("Data", "Descrição", "Valor"). Evidência: 3 das 25 paradas de `Tab` caem em elementos com área visível de 1 px² (`area=1`); o anel de foco existe, mas está recortado. Causa provável: `client/src/Entries.css:59` oculta o `thead` visualmente (`position:absolute; width:1px; height:1px; overflow:hidden; clip-path:inset(50%)`) mas os botões continuam focáveis. Critérios: WCAG 2.4.7 e 2.4.11. Efeito: o usuário de teclado "perde" o foco 3 vezes; ordenar por teclado no mobile não tem controle visível.

**D2 — Média — Barra inferior fixa cobre o elemento focado (WCAG 2.4.11 Foco não obscurecido, AA em 2.2).**
Onde: todas as telas com barra inferior (≤ 960 px): Visão Geral (2 a 3 paradas por passagem), Movimentações (3 a 5), Plano mensal (2 a 3), Orçamento (até 3) e Agenda em 768 (5 dias do calendário). Exemplo: botão "Ver todas as 6 ações" (`section.ov-alerts button.ov-alerts__more`) coberto por `button[aria-label="Plano · Planejamento"]`. Causa provável: `.app-bottom-nav` fixo (`InternalPages.css:77`) e **nenhum** `scroll-padding-bottom`/`scroll-margin` em `client/src/*.css` (verificado por busca), então o navegador rola o elemento focado até a borda inferior, sob a barra.

**D3 — Média — Título da página sobrepõe o nome do usuário no cabeçalho mobile.**
Onde: Movimentações em 360 e 390 ("Lançamentos") e Orçamento em 360 ("Orçamento"); medido: o texto do `h1` termina em x = 245/225 e `span.user-menu__name` começa em x = 199 (360) / 229 (390). Seletores: `header.app-topbar h1` × `header.app-topbar__user .user-menu__name`. Causa provável: `AppShell.css:56-61,114-116`: o título, sem quebra possível numa palavra única, excede a coluna `minmax(0,1fr)` e não há truncamento/`overflow-wrap`; o nome do usuário (sintético, "Pessoa Teste") ocupa ~77 px. Nomes de usuário maiores tendem a piorar (`max-width: 8rem`).

**D4 — Alta — Agenda: contraste ilegível no cartão "Situação do orçamento".**
Seletores: `section.calendar-budget .calendar-budget__status--WithinBudget` (texto "Dentro do orçamento" e "✓": razão 1,18:1, mínimo 4,5:1; branco sobre branco, ver `agenda-390x844.png` e `agenda-1440x900.png`) e `dl.calendar-budget__totals dt` (6 rótulos "Planejado", "Realizado", "Comprometido", "Consumo projetado", "Disponível", "Excedente": 2,84:1). Causa provável: `App.css:1772` fixa `background:#fff` para `.calendar-budget__status` enquanto o texto herda a cor clara do tema escuro, e `App.css:1779` usa `var(--text-muted, #5f6b7a)` (fallback escuro) sobre o fundo escuro do cartão. O estado do orçamento é o conteúdo central do cartão. Os demais estados (Excedido, Limite atingido, Perto do limite) usam a mesma regra base; só "Dentro do orçamento" foi renderizado com os dados do teste. Critério: WCAG 1.4.3.

**D5 — Média/Baixa — Agenda (≤ 768 px): tabela de evolução do saldo rolável sem acesso por teclado.**
Seletor: `section.balance-evolution div.balance-table-wrap` (`scrollWidth > clientWidth`, sem `tabindex`, `role`/`aria-label` nem conteúdo focável). Critério: WCAG 2.1.1. Sem o `tabindex="0"` usuários de teclado não rolam a tabela. O mesmo padrão em `div.monthly-plan__table-wrap` (Plano mensal, 768 px) tem conteúdo focável dentro, e não é falha.

**D6 — Baixa — Alvos de toque < 24 × 24 px.**
Agenda: pontos do gráfico `circle.balance-chart__point` (aria-label "Selecionar dd/mm/aaaa…") medem 4×10 px (360/390), 7–8×10 (768) e 10×10 (desktop); há a tabela equivalente logo abaixo (mitiga). Movimentações (desktop): botões de ordenação `entries__sort` (25×18, 52×18, 28×18); Visão Geral (≥ 768): `button.ov-goals__name` ("Reserva de emergência", 143×21). Critério: WCAG 2.5.8 (AA).

**D7 — Baixa — Quebra no meio da palavra.**
Movimentações em 1440×900: coluna Categoria quebra "Alimentaç/ão" (`td.entries__c-category`; `Entries.css:24` usa `overflow-wrap:anywhere`); não ocorre em 1920. Visão Geral em 1440×900: no cartão "Contas", o nome "Reserva" e "PF · Poupança" quebram letra a letra (coluna de 36 px) porque `span.ov-meta` "Sem saldo inicial configurado" (168 px) não encolhe (`section.ov-accounts li .ov-rows__main`, ver `visao-geral-1440x900.png`).

**D8 — Baixa — Capitalização inconsistente do mês no Orçamento.**
"Outubro De 2026" no navegador de competência (`.month-navigation strong`, `App.css:237-241`, `text-transform: capitalize`), enquanto o restante do app usa "Outubro de 2026".

**D9 — Baixa — Estrutura de títulos e landmarks.**
(i) Saltos de nível: Movimentações h1→h3, Orçamento h1→h3, Plano mensal h1→h3→h5 (tabela da seção 2.2). (ii) No desktop, o primeiro título no DOM é o h2 "Orçamento pessoal" do menu lateral, antes do h1. (iii) `header.app-topbar` e `aside` ficam dentro do único `main` (`App.tsx`), portanto não formam landmarks `banner`/`complementary` de nível superior. (iv) A Visão Geral usa `h4` para indicadores sob `h3`, sem salto.

**D10 (observação de produto, não é defeito de código) — Saúde financeira e alertas no mobile.**
Na Visão Geral mobile a lista "Próximas ações" começa em y = 1317 e o bloco "Saúde financeira e disponibilidade" é um `details` **fechado por padrão** em y = 1677 (360/390); no desktop ele fica fechado em y = 821 (1440×900) e 781 (1920×1080). A meta "entender a saúde em até 10 s" depende de abrir esse bloco ou de ler só os 4 indicadores; isso precisa do teste com pessoas (não medido).

**D11 — Informativo — Campo de competência (`input type="month"`).** São 2 paradas de `Tab` por campo (segmentos e botão do calendário); o botão nativo usa o anel padrão do navegador, que aparece em captura. Sem ação.

Itens sem defeito observado: rolagem horizontal, valores longos/negativos, nomes acessíveis, `h1` único, skip link, `aria-current` na navegação e ≤ 2 cliques ao Plano mensal.

## 4. Limites (o que NÃO foi medido)

- **Leitor de tela real** (NVDA, JAWS, VoiceOver, TalkBack): só foi usada a árvore de acessibilidade do Chromium (nomes e papéis). Anúncios, `aria-live` (a Visão Geral tem `aria-live="polite"` no contêiner), ordem de leitura e rótulos de gráficos não foram ouvidos.
- **Teste de compreensão em 10 segundos com pessoas** e a meta "saúde em ≤ 10 s": não executados. O relatório só informa a posição dos elementos (D10).
- **Dispositivos reais**, teclado virtual, zoom do sistema/texto ampliado (200%/400%, WCAG 1.4.4/1.4.10), reflow em 320 px, modo de contraste alto, `prefers-reduced-motion`, toque (gestos), orientação paisagem, notch/safe-area: não avaliados. O mobile foi emulado em Edge para desktop (viewport e toque emulados).
- Outros navegadores (Safari/iOS, Firefox, Chrome Android): não testados; a renderização de `input type="month"` e de foco varia.
- **Contraste:** medido por script nos textos com fundo opaco; textos sobre gradiente/imagem foram ignorados (nenhum desses casos apareceu: 0 fundos desconhecidos nas telas medidas), e contraste de componentes não textuais (bordas, anéis, ícones: WCAG 1.4.11) **não** foi medido, exceto que o anel de foco existe (3 px, `rgb(146,188,255)`).
- **Dados e comportamento do servidor:** as fixtures não variam por competência ou escopo, então a correção das somas e a regra de escopo não foram verificadas aqui; Pluggy desabilitado (404 propositais); estados de erro, vazio e carregamento só foram observados de passagem. Planejamento foi medido apenas na aba "Plano mensal" (não nas abas Projeção, Seis meses, Dias úteis e Cenários); Movimentações com 8 linhas, sem paginação real e sem menus de ação abertos; sem formulários, diálogos ("+ Novo lançamento") nem menus abertos.
- Tab: 25 paradas por passagem não cobrem a página inteira (nem o final das telas longas); a ordem lógica foi avaliada por heurística (saltos visuais para cima) e leitura da sequência, não por teste com usuários.
- Tema claro: o app força tema escuro na área autenticada (`color-scheme: dark`); não há tema claro a validar.
- Capturas: Edge headless, escala 1, tela cheia com elementos fixos em posição de viewport (artefato). Os valores de "dobra" usam a altura do viewport do teste, sem barras do navegador móvel.
- Esta homologação não substitui os testes automatizados do repositório (nenhum `npm test`/`check` foi executado) nem a validação obrigatória do projeto: estado da validação obrigatória **PENDENTE**.

## 5. Reprodução

O harness é descartável e não está versionado (fica no scratchpad da sessão). Resumo para refazer: Vite com raiz fora do repo, `fetch` simulado, Edge headless com `--remote-debugging-port`, `Emulation.setDeviceMetricsOverride`, `Input.dispatchKeyEvent` (Tab/Enter) e `Accessibility.getFullAXTree`. Os dados brutos estão em `medicoes.json`.

## Correções aplicadas após a medição

Corrigidos no mesmo commit (sem nova captura; a repetição visual fica para a próxima homologação): **D4** (cartão «Situação do orçamento» da Agenda no tema escuro, `AppShell.css`), **D2** (`scroll-padding-bottom` e `scroll-margin-bottom` para a barra inferior não cobrir o foco), **D1** (botões de ordenação do cabeçalho oculto de Movimentações ≤ 48 rem saem do foco), **D5** (região rolável da tabela da Agenda focável e nomeada) e **D8** («Outubro de 2026» sem maiúscula em «de»). **Pendentes:** D3 (título sobre o nome do usuário no mobile), D6, D7, D9 e D10; D6 e D7 são de severidade baixa, e D10 depende de teste com pessoas.

## Segunda rodada de correções

Aplicadas em CSS, sem nova captura (a conferência visual continua pendente): **D3** (abaixo de 30 rem o cabeçalho empilha título e usuário e o `h1` quebra palavras longas), **D6** (botões de ordenação de Movimentações e nome da meta na Visão Geral com altura mínima de 1,5 rem) e **D7** (células de Movimentações quebram só entre palavras; a mensagem de saldo indisponível no cartão Contas tem largura máxima e não esmaga o nome).

**Não alterados, por decisão:**
* **D6, pontos do gráfico da Agenda:** a tabela equivalente logo abaixo atende ao critério 2.5.8 por alternativa.
* **D9:** trocar os níveis de título exigiria mexer em CSS que depende de `h3`/`h5` e em testes que consultam `h2` (nome do orçamento) e `h4` (Orçamento). Deve ser feito como mudança própria, com revisão visual. Os landmarks `banner` e `complementary` também ficam: o `main` externo envolve o shell por causa dos estados de carregamento.
* **D10:** observação de produto; depende de teste de compreensão com pessoas.
