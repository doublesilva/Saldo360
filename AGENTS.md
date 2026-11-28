# Orientações para agentes de desenvolvimento — Saldo360

Leia e respeite a [Diretriz de automação](docs/DIRETRIZ-AUTOMACAO.md) antes de projetar ou implementar qualquer rotina operacional ou financeira: o fluxo normal funciona sozinho, com decisões baseadas em evidências, diagnóstico das exceções e intervenção humana somente quando não houver evidência suficiente.

Regras do repositório: não criar despesas duplicadas, não confirmar pagamento sem evidência, não alterar valores por suposição insegura; push, deploy e sincronização Pluggy em produção só com autorização explícita.

Leia também a [Diretriz de UX e Inteligência Financeira](docs/DIRETRIZ-UX-INTELIGENCIA-FINANCEIRA.md) e a [memória dos agentes](docs/AGENT-MEMORY.md) ao avaliar, especificar ou implementar evoluções relevantes. Considere em conjunto as perspectivas de UX, arquitetura .NET e análise financeira. O aceite exige correção, consistência, compreensão, rastreabilidade e utilidade para decisões, com testes automatizados e validação desktop e mobile conforme a diretriz.
