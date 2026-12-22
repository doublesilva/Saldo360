# FINUX-32 — roteiro da homologação com pessoas

O que é medido por script ou teste automatizado já foi conferido (seção 3). Este roteiro cobre o que depende de pessoas. Não registre valores nem nomes reais: o repositório é público.

## 1. Leitor de tela (cerca de 15 minutos)

No Windows, NVDA com o Chrome ou o Edge; no celular, TalkBack ou VoiceOver. Sem olhar para a tela, ou com ela apagada:

| Passo | Esperado |
|---|---|
| Abrir a Visão Geral | Anuncia "Visão Geral · Saldo360" e, ao terminar, o mês carregado. Não lê a página inteira sozinho |
| Navegar pelos títulos (tecla H no NVDA) | Um título por seção, em ordem, sem saltos |
| Ouvir a situação do mês e o menor saldo previsto | Rótulo, valor, sinal negativo e data fazem sentido juntos |
| Abrir "Ver itens" e fechar com Esc | Anuncia a janela e o nome do indicador; o foco volta ao botão |
| Ir à Agenda e abrir um compromisso | Anuncia nome, data e valor; Esc fecha |
| Abrir "Novo lançamento", passar pelos campos e voltar | Anuncia o título do formulário e o nome de cada campo; ao voltar, o foco não se perde |

Anote em cada passo: conseguiu, conseguiu com dificuldade ou não conseguiu, e o que foi ouvido.

## 2. Compreensão em 10 segundos (cinco pessoas)

1. Use dados de demonstração, nunca o orçamento real de alguém. Metade das pessoas no computador, metade no celular.
2. Diga: "Esta é a página inicial de um aplicativo de orçamento. Olhe por 10 segundos." Mostre a Visão Geral e esconda.
3. Pergunte, sem ajudar: "Como está a situação deste mês?" e "O que essa pessoa deveria fazer primeiro?"
4. Conta como acerto quem disser, com as próprias palavras, a mesma situação do veredito (sobra, depende de crédito ou não cobre).

| Pessoa | Aparelho | Explicou a situação? | O que disse |
|---|---|---|---|
| 1 | | | |
| 2 | | | |
| 3 | | | |
| 4 | | | |
| 5 | | | |

Aceite: quatro acertos em cinco. Abaixo disso, registrar o que confundiu antes de mudar a tela.

## 3. Conferido sem pessoas (22/12/2026)

* **Zoom:** as 19 telas a 200% (1440 → 720 px) e a 400% (1280 → 320 px), sem rolagem lateral da página, texto cortado ou conteúdo fora da tela.
* **Contraste e nomes:** nenhum texto abaixo de 4,5:1 (3:1 no texto grande) e nenhum controle sem nome no estado inicial das telas.
* **Teclado:** Visão Geral, Agenda e formulário de lançamento percorridos com Tab, sempre com foco visível.
* **Títulos, região principal e nome da aba:** teste automatizado em todas as rotas (`PersonalFinanceRouting.test.tsx`).
* **Limites:** contraste de ícones e bordas, formulários e menus abertos a 200% e outros navegadores não foram medidos.
