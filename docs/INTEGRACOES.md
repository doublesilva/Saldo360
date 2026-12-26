# Integrações de terceiros

Contrato para o Saldo360 usar serviços de terceiros com credenciais informadas pelo administrador. Começa pelo Telegram (FINUX-23, #47).

## Quem faz o quê

- **Administrador da instalação:** informa, testa, troca e remove a credencial. É indicado em `INTEGRATIONS_ADMINISTRATORS`; ser dono de um orçamento não basta. Os demais recebem 404.
- **Cada pessoa:** escolhe usar a integração e consente. No Telegram, há um bot para todos e cada pessoa vincula a própria conversa.

## Proteção da credencial

- Cifrada com AES-256-GCM antes de ir ao banco. A chave-mestra fica em arquivo no servidor: as chaves do Data Protection estão no mesmo banco e não protegeriam uma cópia dele.
- O nome da integração e a identificação da chave entram na autenticação da cifra: um valor copiado para outra integração não abre.
- Nenhuma resposta, registro ou mensagem de erro repete o que foi digitado. Depois de salva, só aparecem o estado, o nome público da conta e a data.
- Só é salva a credencial que o terceiro reconheceu naquele momento. Se ele estiver fora do ar, nada muda.
- A tabela `integration_credentials` é da instalação: não tem `workspace_id` e não entra em "Apagar dados".

## API (`/api/integrations`)

| Rota | Efeito |
| --- | --- |
| `GET /access` | Diz se a pessoa é administradora; só decide se a aba aparece |
| `GET /` | Integrações disponíveis, campos, estado (`NotConfigured`, `Configured`, `Unreadable`) e se há chave-mestra |
| `PUT /{integração}/credential` | Confere no terceiro e salva |
| `POST /{integração}/test` | Confere a credencial salva, sem enviar nada |
| `DELETE /{integração}/credential` | Apaga o segredo; mantém o identificador público da conta |

## Tela

Configurações → **Integrações**, só para o administrador; para os demais, o link direto abre a primeira aba. Os campos vêm do contrato, então uma integração nova não exige
tela própria. A credencial digitada some ao salvar. Remover pede confirmação na própria tela.

## Como acrescentar uma integração

1. Implemente `IIntegrationProvider`: descrição e campos, conferência no terceiro e o que fazer quando a conta mudar.
2. Registre-a na injeção de dependências ao lado de `TelegramIntegration`.
3. Leia a credencial por `IIntegrationCredentials` a cada uso, para troca e remoção valerem sem reiniciar.
4. Desligue os registros do cliente HTTP se a credencial fizer parte do endereço.

O código é sempre do próprio aplicativo. Carregar componentes de fora em execução daria a eles acesso aos dados financeiros. Pluggy e IA continuam com a configuração atual.

## Troca de bot do Telegram

Outra credencial do mesmo bot mantém os vínculos. Um bot diferente cancela todos: a conversa aberta com o anterior não autoriza o novo, e cada pessoa vincula de novo.

## Entrega

- **Parte 1 (em produção desde 26/12/2026):** cofre, administrador, contrato, API e Telegram lendo do cofre.
- **Parte 2 (em produção desde 26/12/2026):** aba "Integrações" em Configurações. O vínculo real funcionou; falta conferir a primeira mensagem enviada.
