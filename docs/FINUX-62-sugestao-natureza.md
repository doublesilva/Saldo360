# FINUX-62: sugestão de tipo da despesa e de categoria essencial

Issue #37. A meta de despesas fixas só conta o que está classificado como Fixa. Sem classificação, ela mostra zero mesmo com contas fixas pagas.

## Tipo da despesa (fixa ou variável)

O servidor compara despesas de mesma descrição na mesma conta ou cartão, nos 6 meses que terminam no período em revisão (`ExpenseNatureSuggester`):

| Evidência | Sugestão |
|---|---|
| A pessoa já classificou despesas iguais, sempre com o mesmo tipo | O tipo escolhido |
| Uma cobrança por mês em 3 meses ou mais, com o maior valor até o dobro do menor, ainda ativa no mês do período ou no anterior | Fixa |
| Média de 3 ou mais compras por mês em 3 meses ou mais | Variável |

Escolhas divergentes não geram sugestão. Também ficam sem sugestão: parcelas no cartão, financiamento de fatura, juros, IOF e multas, marketplaces, Pix por QR Code sem favorecido, previsões e dívidas.

A tela Automação > Automações > Revisar classificação mostra a evidência e os lançamentos que mudam. A confirmação vale para o grupo inteiro, inclusive meses anteriores da janela. O servidor recalcula a sugestão antes de gravar: se algo mudou, responde 409 e não grava nada. Só o tipo muda.

Novas cobranças continuam chegando sem tipo e voltam como sugestão, agora com base na escolha confirmada. Nada é classificado sem confirmação.

## Categoria essencial

Em Categorias, "Sugerir categorias essenciais" lista categorias com nome típico de necessidade básica e gasto em pelo menos 2 dos 3 últimos meses fechados. O tipo Fixa nunca é usado como evidência. A pessoa marca uma por vez, e a cobertura em Saúde financeira passa a usá-la.

## API

- `GET .../pluggy-integration/classification-review?kind=nature`: campo novo `natureSuggestions`, só na primeira página.
- `POST .../pluggy-integration/classification-review/nature`: confirma uma sugestão exibida.
- `GET .../categories/essential-suggestions`: só leitura.

Sem migração.
