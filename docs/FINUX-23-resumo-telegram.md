# FINUX-23 — Plano para o resumo automático via Telegram

## Entrega em duas partes

- **Parte 1 (em produção desde 22/12/2026, desligada até configurar o bot):** vínculo com confirmação dos dois lados, agenda, cancelamento e aviso sem valores.
- **Parte 2 (22/12/2026):** valores da Visão Geral, com prévia e consentimento separado.

**Credencial do bot (26/12/2026):** sai do `.env` e passa ao cofre cifrado, cadastrada pelo administrador. Um bot serve a todos. Ver `docs/INTEGRACOES.md`. O cofre e a aba "Integrações" estão em produção. O vínculo real funcionou em 26/12/2026; falta conferir a primeira mensagem enviada.

Como a parte 1 funciona: em Configurações, a pessoa escolhe quando receber e abre um link de uso único, válido por 10 minutos. O bot envia um código à conversa privada; a pessoa o digita no aplicativo e consente com o texto mostrado. O cancelamento é feito em Configurações, com `/parar` na conversa ou ao bloquear o bot, e apaga o identificador da conversa. O servidor consulta o Telegram, então nenhum endereço do Saldo360 precisa ficar exposto.

Estados de uma entrega: só limite de envio e conexão que nem se abriu são tentados de novo, até 5 vezes. Entrega sem confirmação do Telegram fica registrada como incerta e não se repete. Uma janela perdida há mais de 12 horas não é enviada com atraso. Mudar o conteúdo exige nova versão e novo consentimento.

Como a parte 2 funciona: com o aviso ativo, a pessoa escolhe as seções, vê a mensagem com os dados de agora e autoriza. O consentimento registra as seções, a conta principal e a versão (`TelegramSummaryContent.ValuesVersion`). Se a conta principal ou a versão mudar, o resumo fica suspenso até nova autorização e o aviso simples segue. Parar de enviar o resumo não cancela o aviso; cancelar o aviso apaga também essa autorização.

**Versão 2 da mensagem (em produção desde 26/12/2026).** Troca os quatro valores soltos por cinco seções, com saudação, primeiro nome e data de Brasília. Quem autorizou a versão 1 recebe o aviso simples até aceitar a nova.

| Seção | Origem na Visão Geral | Leitura |
| --- | --- | --- |
| Saúde financeira | `decision.verdict` | 🔴 Crítica: depende do cheque especial ou não cobre os pagamentos. 🟠 Atenção: coberta só com receita estimada. 🟢 Estável: coberta |
| Orçamento mensal | `pfBudgetControl` (contas PF, percentual projetado) | 🔴 acima da meta; 🟢 dentro; ⚪ sem meta. Sem cartões, a linha deles some |
| Fechamento projetado | `planActual.overdraft` e `decision.recovery` | Recuperação no mês, variação até o fechamento e situação da meta. Sem cheque especial no mês, mostra o saldo no fim do mês |
| Saída do cheque especial | `monthly-plan/overdraft-outlook` | Previsão com o que já é conhecido e, quando muda o resultado, também gastando até as metas. Some para quem não usa o limite |
| Atenção para hoje | `decision.commitments` e `commitments` | Vencidos e a próxima data entre contas e faturas |

Botões: "Ver pendências" (Agenda, só com vencidos) e "Abrir Saldo360". O endereço tem só a origem e um caminho fixo. `/parar` continua valendo; a instrução fica na tela e no aviso simples.

**Enviar agora (implementado localmente em 26/12/2026).** Com o aviso ativo, o botão em Configurações põe uma entrega na fila e acorda o envio; a tela acompanha até sair. Vale o mesmo consentimento, conteúdo e tratamento de falha do envio programado, e a agenda não muda. Com uma entrega na fila, ou menos de um minuto depois da última, o pedido é recusado, para não repetir a mensagem.

Regras do conteúdo (`TelegramValuesComposer`):

- São os mesmos campos da Visão Geral para o mês corrente; nada é recalculado. Nomes de conta, cartão e lançamento não seguem. O primeiro nome só segue quando é um nome simples, nunca um e-mail.
- Nenhuma seção segue sem sincronização em dia e posição do banco de até 48 horas.
- Saúde, fechamento e saída exigem ainda cobertura completa e veredito confirmado. Depender só de receita estimada não bloqueia: a mensagem avisa. O que falta é citado como fora da mensagem.
- A autorização é lida ao montar a mensagem e de novo ao reservar o envio. Se mudou no intervalo, sai o aviso simples.
- O texto da mensagem não é guardado nem registrado; a entrega guarda só se levou o resumo e em qual versão.

## Consentimento e conteúdo

- A opção começa desligada. O titular do orçamento escolhe periodicidade, horário no fuso do orçamento e quais indicadores incluir. Uma confirmação no aplicativo registra consentimento, escopo e versão do conteúdo.
- Vincular apenas conversa privada com confirmação dos dois lados. O usuário autenticado recebe um desafio de uso único e validade curta. O bot confirma a posse da conversa e o usuário aprova a vinculação na área autenticada. Desvincular ou revogar deve suspender novas entregas imediatamente.
- O conteúdo padrão informa disponibilidade de um resumo e leva à área autenticada, sem valores, nomes de conta, transações ou dados pessoais. A inclusão de valores exige consentimento separado, com prévia do que será compartilhado. Excluir URLs com dados financeiros ou credenciais.

## Dados, entrega e exceções

- Usar competência, escopo, horário de cálculo e cobertura da Visão Geral. Incluir valores somente quando a fonte do bloco corresponder ao recorte autorizado e a cobertura for completa. Sinalizar ausência de cobertura e apontar a análise no aplicativo.
- Gerar a entrega a partir de uma fila persistente, com chave única por inscrição, janela e versão do resumo. Verificar consentimento antes de gerar e antes de enviar. Retentar apenas falhas explicitamente transitórias. Quando a entrega for incerta após timeout, registrar o diagnóstico sem repetir automaticamente o envio.
- Manter credenciais do bot em configuração protegida do servidor. Evitar guardar conteúdo ou token em logs. Registrar referência da inscrição, horário, versão do resumo e resultado, protegendo o identificador de conversa.
- Criar testes de isolamento do orçamento, revogação antes do envio, duplicação, dado parcial, falta de sincronização e indisponibilidade do provedor. Validar primeiro com conta e conteúdo sintéticos.

Este item especifica o fluxo e os critérios de aceite. A ativação real depende de credencial, canal de teste e consentimento do titular.
