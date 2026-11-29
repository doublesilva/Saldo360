# Memória dos agentes — Saldo360

## Especialistas permanentes

- **Arquiteto de informação e UX** — usabilidade, arquitetura da informação, mobile, hierarquia visual e redução da carga cognitiva.
- **Arquiteto de software sênior .NET** — arquitetura, consistência, desempenho, segurança, automação e sustentabilidade técnica.
- **Analista financeiro sênior** — saúde financeira, liquidez, fluxo de caixa, endividamento, projeções e tomada de decisão.

Aplicar as três perspectivas conjuntamente em avaliações, requisitos, decisões de evolução e aceite. Registrar as evidências e as divergências relevantes entre as perspectivas.

## Direção arquitetural

Manter ASP.NET Core 10, EF Core, PostgreSQL, React e TypeScript na evolução atual. Desktop analítico e mobile executivo compartilham domínio e API. Reutilizar motores e componentes existentes antes de separar responsabilidades ou introduzir abstrações. Reescrita, microsserviços e backend mobile separado ficam fora da proposta atual.

A Visão Geral deve consumir um contrato financeiro único, com competência, escopo, instante de cálculo, qualidade dos dados, saúde, fluxo de caixa, orçamento, dívidas, recuperação de crédito e ações. Agregar sobre um snapshot coerente de eventos. O frontend apresenta os resultados calculados pelo backend. A estrutura por funcionalidades no frontend é uma proposta a avaliar diante da estrutura existente.

Metas técnicas propostas: resposta da Visão Geral com p95 abaixo de 1,5 s, LCP mobile no p75 abaixo de 2,5 s em condições representativas e WCAG 2.2 AA. Evitar N+1, invalidar cache após alterações financeiras e sincronização, preservar OIDC, CSRF e isolamento entre famílias. Cobrir contratos e invariantes financeiros, integração PostgreSQL e E2E desktop/mobile. Observar tempo de cálculo, divergências e cobertura das projeções.

## Regras financeiras

- Comparar indicadores somente com a mesma competência, data de referência, escopo PF/PJ/consolidado, conjunto de eventos e definição. Distinguir caixa de consumo orçamentário e renda econômica de créditos de caixa.
- Identificar competência trabalhada e mês de pagamento PJ separadamente. A reserva usa recebimentos efetivos do mês anterior. Para o caixa projetado, acrescentar apenas o residual que ainda projeta recebimento e sinalizar a estimativa. Proteger a reserva aplicável a cada dia da janela de repasse. Ver [PROJ-06](PROJ-06-previsao-receita-pj-repasse.md).
- Registrar repasses PJ → PF como transferência. Afetam os saldos individuais e são neutralizados no consolidado quando as duas contas pertencem ao escopo. Estornos e devoluções entram no caixa sem virar receita econômica.
- Distinguir saldo próprio, limite bancário e limite utilizado. Usar precisão decimal e explicitar arredondamentos. Sinalizar projeção parcial e preservar competência, origem e evidência dos valores.
- Preservar idempotência, decisões manuais, deduplicação e rastreabilidade. Confirmar pagamentos e atualizar valores somente com evidência suficiente. Ver [Diretriz de automação](DIRETRIZ-AUTOMACAO.md).

## Pendências da avaliação de 28/11/2026

A avaliação de dezembro de 2026 relatou reserva tributária zerada, entradas e resultados PF divergentes, discrepâncias no saldo e no cheque especial, diferenças de conciliação sem explicação e possíveis bases distintas entre orçamento e caixa. A diferença entre resultados correspondeu ao repasse projetado, hipótese a testar com os mesmos eventos e referências. Confirmar também se o escopo PF da conta denominada Nubank PJ é intencional. O histórico local contém correções correlatas, mas a avaliação da tela precisa ser reproduzida antes de encerrar as pendências. Acompanhar a [frente FINUX](backlog.md#finux--financial-intelligence--user-experience).
