# FINUX-23 — Plano para o resumo automático via Telegram

## Entrega em duas partes

- **Parte 1 (pronta em 22/12/2026, falta publicar):** vínculo com confirmação dos dois lados, agenda, cancelamento e aviso sem valores.
- **Parte 2 (não iniciada):** valores da Visão Geral, com prévia e consentimento separado.

Como a parte 1 funciona: em Configurações, a pessoa escolhe quando receber e abre um link de uso único, válido por 10 minutos. O bot envia um código à conversa privada; a pessoa o digita no aplicativo e consente com o texto mostrado. O cancelamento é feito em Configurações, com `/parar` na conversa ou ao bloquear o bot, e apaga o identificador da conversa. O servidor consulta o Telegram, então nenhum endereço do Saldo360 precisa ficar exposto.

Estados de uma entrega: só limite de envio e conexão que nem se abriu são tentados de novo, até 5 vezes. Entrega sem confirmação do Telegram fica registrada como incerta e não se repete. Uma janela perdida há mais de 12 horas não é enviada com atraso. Mudar o conteúdo exige nova versão e novo consentimento.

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
