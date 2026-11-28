# Diretriz de UX e Inteligência Financeira — Saldo360

O Saldo360 ajuda pessoas e famílias a compreender, controlar e melhorar sua saúde financeira, antecipar riscos e tomar decisões. Toda evolução relevante deve considerar conjuntamente UX, arquitetura .NET e análise financeira. Consulte os [perfis permanentes](AGENT-MEMORY.md) e a [Diretriz de automação](DIRETRIZ-AUTOMACAO.md).

## Princípios obrigatórios

1. Começar pela pergunta que o usuário precisa responder, como quanto pode gastar ou quando deixará de depender do cheque especial.
2. Usar uma fonte única de verdade para os indicadores financeiros.
3. Distinguir dinheiro próprio, crédito bancário, realizado e projetado.
4. Organizar a informação em três níveis. Entender mostra saúde, saldo e prioridades. Decidir abre planejamento e simulações. Investigar revela lançamentos, composição e conciliação.
5. Priorizar uma experiência mobile dedicada, compacta e orientada à ação.
6. Remover textos, indicadores e funções redundantes.
7. Permitir rastrear cada valor até sua composição e origem.
8. Explicar o risco, seu impacto e as alternativas disponíveis.
9. Automatizar operações e reservar a intervenção humana a decisões estratégicas e exceções fundamentadas.
10. Sinalizar qualidade insuficiente e evitar recomendações definitivas quando os dados não as sustentarem.
11. Compartilhar regras de domínio, contratos e componentes entre desktop e mobile.
12. Avaliar funcionalidades pelo valor ao usuário, pela integridade financeira e pelo custo de manutenção.

## Experiência e aceite

A navegação proposta agrupa Início, Agenda, Movimentações, Planejamento e Mais. No mobile, usar barra inferior com cinco opções, competência e escopo no topo, até quatro indicadores principais e dois alertas iniciais. Manter o indicador principal acima da dobra e oferecer detalhamento sob demanda. Usar listas no lugar de tabelas extensas, gráficos compactos, diagnóstico único para inconsistências e acesso à configuração após concluir o onboarding. Mostrar centavos no detalhe quando o resumo arredondar valores. No desktop, privilegiar comparação, planejamento e análise detalhada.

Avaliar saúde financeira em cinco dimensões: liquidez, equilíbrio de caixa, controle orçamentário, endividamento e reserva/proteção. Sinalizar dimensões sem dados suficientes. Destacar saldo próprio, disponibilidade segura, resultado mensal, menor saldo projetado, data de recuperação, cobertura de despesas essenciais, comprometimento de renda, custo de dívidas, capacidade de poupança e patrimônio líquido conforme a cobertura disponível. Simulações devem explicitar premissas e impacto sobre caixa, orçamento e dívida.

O aceite exige informações corretas, consistentes, compreensíveis, rastreáveis e úteis à decisão, com testes automatizados e validação desktop e mobile. Metas propostas: entender a saúde em até 10 segundos, alcançar decisões principais em até duas interações, rastrear todos os valores, demonstrar impacto em todos os cenários de compra suportados e eliminar indicadores contraditórios, diferenças sem diagnóstico e movimentos duplicados.
