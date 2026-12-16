# FINUX-28 a FINUX-33 — identidade visual, tokens, componentes e composição responsiva

## 1. Identidade visual (FINUX-28)

* Referência: carteira branca com barras verdes sobre fundo azul (`Saldo360_OAuth_120x120.png`).
* Arquivos versionados em `client/public/`: `saldo360-brand.png` (120×120, original), `saldo360-192.png`, `saldo360-512.png` e `saldo360-maskable.png` (512×512 com margem de segurança). Os três últimos foram gerados a partir da arte de 120 px e por isso são suaves; substituir pela arte vetorial/alta resolução quando existir.
* Uso: favicon e `apple-touch-icon` (`index.html`), manifesto instalável (`manifest.webmanifest`, coordenado com FINUX-24), cabeçalho das páginas fora do shell (`App.tsx`), barra lateral e barra superior no mobile (`AppShell.tsx`). A classe `.saldo360-brand` define o tamanho e o recorte; a imagem é decorativa (`alt=""`) porque o nome «Saldo360» está ao lado em texto.
* Consentimento OAuth: o recorte do arquivo de 120 px é o do próprio consentimento. A conferência na tela real do provedor depende do projeto OAuth e **não foi feita nesta sessão**.
* `saldo360.svg` e `favicon.svg` ficaram sem referência no cliente; podem ser removidos após a conferência da instalação em dispositivo real.

## 2. Tokens semânticos e tipografia (FINUX-29)

Definidos em `client/src/index.css` (`:root`, claro e escuro do sistema) e sobrescritos em `AppShell.css` para o shell autenticado escuro.

| Papel | Tokens |
| --- | --- |
| Superfície | `--bg`, `--surface`, `--surface-muted` |
| Texto | `--text`, `--muted` |
| Borda e foco | `--border`, `--focus` |
| Ação | `--action`, `--action-text` (aliases de `--accent` / `--on-accent`) |
| Estado | `--state-ok`, `--state-warning`, `--state-danger`, `--state-info` |
| Séries de gráfico | `--series-1` … `--series-7`, `--series-other`, `--series-none` (distintas dos estados) |
| Espaçamento | `--space-1` a `--space-6` |
| Raio | `--radius-control`, `--radius-panel`, `--radius-pill` |
| Tipografia | `--font-ui`, `--font-number`, `--text-xs` a `--text-lg`, `--text-metric` |

Números usam `font-variant-numeric: tabular-nums` (`.financial-amount`, `.internal-page`, `.ov-mono`). A Visão Geral (`Overview.css`) passou a derivar seus tokens locais `--ov-*` dos tokens compartilhados.

Paleta única (F8, relatório Folio): um só tom de ação (`--accent`); verde (`--ok`) e vermelho (`--fail`) para o sinal do valor; âmbar (`--warning`) para atenção, inclusive passar do limite do orçamento; vermelho de alerta reservado ao aviso de prioridade alta. Folhas de tela não definem cor fixa nem usam variável fora do sistema de tokens — `layout-tests/PaletteContract.test.ts` verifica.

Contraste: `layout-tests/DesignTokens.test.ts` calcula a razão WCAG nos três temas — texto, estados e ação ≥ 4,5:1 sobre `--bg`, `--surface` e `--surface-muted`; foco e séries ≥ 3:1.

## 3. Componentes financeiros (FINUX-30)

| Componente | Arquivo | Uso |
| --- | --- | --- |
| Valor monetário | `components/FinancialAmount.tsx` | BRL com centavos por texto exato (sem `number`); `null` = «Indisponível», `0.00` = `R$ 0,00`; negativo em tom de perigo e sempre com sinal. |
| Natureza do valor | `components/FinancialKind.tsx` | Etiqueta em texto: Saldo próprio, Limite do banco, Realizado, Projetado. |
| Cartão de indicador | `components/FinancialMetric.tsx` | Rótulo + natureza + valor + «Dado parcial» + nota de origem. |
| Estados | `components/OperationalFeedback.tsx` | Carregando, vazio, erro (com nova tentativa), **dado parcial** e **indisponível**. |
| Seletor de competência | `components/CompetenceInput.tsx` | Aceita só `AAAA-MM`. Usado na Visão Geral e no Planejamento. |
| Alerta / lista | `overview/OverviewAlerts.tsx`, `OverviewLists.tsx` | Gravidade em texto; evidências sob demanda. |
| Gráfico | `ProjectionCharts.tsx`, `OverviewEvolution.tsx` | Séries com `--series-*`; texto alternativo e tabela equivalente. |

A vitrine executável dos estados é `components/FinancialComponents.test.tsx`. Regra: estado nunca depende só de cor.

## 4. Composição responsiva (FINUX-31)

Base: FINUX-08 (navegação), FINUX-10 (indicadores) e FINUX-11/12 (mobile).

* **Desktop (≥ 62 rem de contêiner):** painel em quatro níveis (`.ov-dashboard-lead`, seis colunas): saldo atual, saldo projetado e resultado; evolução diária do saldo (2/3) e recuperação do cheque especial (1/3); movimentação, orçamento PF e «Próximas ações» (logo após os indicadores no celular); abaixo, orçamento detalhado, evolução de seis meses e lançamentos, com as conferências em «Investigar»; coluna lateral com contas, compromissos e metas.
* **Mobile (≤ 42 rem):** competência e escopo, sino e novo lançamento em uma linha (`.ov-context`), com os campos sob demanda; o primeiro saldo em destaque logo abaixo e os dois seguintes lado a lado; até quatro indicadores; dois alertas iniciais (`OverviewAlerts compact`); fluxo PF/PJ e saúde em painéis recolhíveis; barra inferior com cinco destinos (`AppShell`).
* **Shell no mobile (≤ 60 rem):** o usuário e o «Sair» ficam no menu lateral, aberto por «Mais» ou pelo botão de menu; a barra inferior mostra ícone (`components/Icon.tsx`) e nome em cada destino.
* **Lançamentos no mobile (≤ 48 rem):** mês, «Filtros» e Todos/Receitas/Despesas à vista; os demais filtros abrem sob demanda e o botão conta os que estão ativos. Os grupos ficam em uma linha que desliza; em ordem de data, um cabeçalho por dia substitui a data da linha, sem soma do dia (ele pode continuar na página seguinte). O ícone da categoria (`categoryIcon.ts`) é só apoio: o nome continua escrito.
* **Movimentação (`OverviewMovement`):** uma barra única divide receitas (verde) e consumo (azul, a mesma cor do realizado no orçamento) na proporção entre eles, com os dois valores escritos acima. Os dois são sempre do mesmo período e da perspectiva do orçamento; resgates e crédito para Pix ficam fora da barra. Sem um dos valores, com consumo negativo ou com os dois zerados, a barra não aparece.
* **Ocultar valores (`privacy.ts`):** o botão do cabeçalho troca toda quantia por `R$ ••••` (sem sinal, mesma largura para qualquer valor) e a escolha fica gravada no aparelho. A máscara está em `formatBrlDecimal`, `pluggyFormat.money` e na célula da Agenda: nenhuma tela deve escrever o texto da API direto. Datas, percentuais, cores e gráficos continuam visíveis. Perguntas de confirmação e o resumo antes de salvar uma compra usam `formatBrlExact` e sempre mostram a quantia; campos abertos para edição também. Campos de configuração sempre à vista recebem a classe `private-value` e só mostram o valor enquanto estão em foco.
* O layout se adapta pela largura do **contêiner** (`container: ov`), não da janela, porque o menu lateral consome 15,5 rem. Nenhum valor é truncado: há quebra de linha (`overflow-wrap: anywhere`).
* Os mesmos dados, competência e escopo alimentam os dois layouts (uma única consulta por bloco).

## 5. Homologação (FINUX-32)

Capturas, medições e defeitos: `docs/finux-capturas/RELATORIO.md`. Não substituem testes com pessoas: a compreensão da saúde em 10 s e o uso de leitor de tela real continuam a medir.

## 6. Telas financeiras (FINUX-33)

Migradas para `FinancialAmount`: Movimentações (totais do grupo e impacto líquido), Agenda (detalhe do compromisso: projetado, ajuste, real confirmado e diferença; resumo do orçamento), Orçamento (resumo por categoria e cartões de meta) e Planejamento (seletor de competência). Rotas, filtros e contratos da API não mudaram. A rastreabilidade indicador → lançamento segue o detalhamento de FINUX-17 e a navegação «Ver todos» da Visão Geral para Movimentações; a Agenda, o Plano mensal e as demais telas de Planejamento mantêm seus formatadores locais onde o texto de «não disponível» difere e ficam para uma próxima rodada.
