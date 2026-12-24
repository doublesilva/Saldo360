/** O que "Resetar orçamento" apaga, por assunto. Toda tabela do orçamento precisa de um nome aqui: layout-tests/ResetInventory.test.ts confere com o servidor. */
export const resetGroups: readonly { title: string; items: Readonly<Record<string, string>> }[] = [
  { title: 'Contas e lançamentos', items: { accounts: 'Contas', accountBalanceAnchors: 'Saldos informados pelo banco', transactions: 'Lançamentos', transfers: 'Transferências', bankRefunds: 'Devoluções' } },
  { title: 'Cartões e faturas', items: {
    creditCards: 'Cartões', creditCardPurchases: 'Compras no cartão', creditCardInstallments: 'Parcelas do cartão', creditCardInvoices: 'Faturas', creditCardInvoicePayments: 'Pagamentos de faturas',
    creditCardInvoiceAdjustments: 'Ajustes de faturas', creditCardInvoiceConsolidations: 'Versões oficiais de faturas', plannedInvoiceReconciliations: 'Conciliações de faturas',
    creditCardImportBatches: 'Lotes de importação', creditCardImportItems: 'Itens de importação', creditCardImportedInstallments: 'Parcelas importadas',
  } },
  { title: 'Previsões, recorrências e dívidas', items: {
    plannedTransactions: 'Previsões', plannedTransfers: 'Transferências previstas', plannedTransferRecurrences: 'Transferências mensais', recurrences: 'Recorrências', recurrenceMaterializations: 'Previsões criadas por recorrências',
    obligationSettlements: 'Baixas de compromissos', amountConfirmationEvents: 'Confirmações de valor', debts: 'Dívidas', debtInstallments: 'Parcelas de dívidas', debtPayments: 'Pagamentos de dívidas',
    debtInstallmentReconciliations: 'Conciliações de dívidas',
  } },
  { title: 'Orçamento, metas e categorias', items: {
    categories: 'Categorias', categoryMerges: 'Fusões de categorias', categoryMergeItems: 'Registros de fusões de categorias', budgets: 'Orçamentos mensais', budgetTargets: 'Metas por categoria', budgetRuleChanges: 'Alterações de metas', monthlyAggregateTargets: 'Metas mensais agregadas',
    goals: 'Objetivos', goalAllocations: 'Valores reservados para objetivos',
  } },
  { title: 'Patrimônio', items: { assets: 'Bens', assetValuations: 'Avaliações de bens', netWorthSnapshots: 'Histórico mensal do patrimônio' } },
  { title: 'Planejamento e parâmetros de cálculo', items: {
    planLines: 'Linhas do plano mensal', planHistory: 'Histórico do plano', nonWorkingDays: 'Dias não trabalhados', incomeForecasts: 'Previsão de receita PJ', incomeForecastMonths: 'Ajustes da receita PJ',
    foodProvisions: 'Provisão de alimentação', planningScenarios: 'Cenários', planningMonthlyParameters: 'Parâmetros mensais dos cenários', overdraftRecoverySnapshots: 'Histórico do cheque especial',
    overdraftExitPlans: 'Plano de saída do cheque especial',
  } },
  { title: 'Dados importados do banco', items: {
    pluggyItemLinks: 'Conexões', pluggyAccountLinks: 'Contas vinculadas', pluggyImportedTransactions: 'Movimentos importados', pluggyTransactionChanges: 'Alterações de movimentos', pluggyPostings: 'Lançamentos gerados',
    pluggyTransferRejections: 'Transferências recusadas', pluggyCardBills: 'Faturas do banco', pluggyCardBillPayments: 'Pagamentos informados pelo banco', pluggySyncRuns: 'Sincronizações', pluggySyncStates: 'Situação das sincronizações',
    pluggyAutomationSettings: 'Configuração da automação', pluggyCategorizationRuns: 'Execuções da categorização', pluggyRecoveryCheckpoints: 'Pontos de recuperação',
  } },
  { title: 'Documentos, avisos e carga inicial', items: {
    documentInboxItems: 'Documentos', serviceAccountBindings: 'Vínculos de serviços', emailCollectorCheckpoints: 'Pontos da coleta de e-mail', telegramSummarySubscriptions: 'Vínculo do aviso pelo Telegram',
    telegramSummaryDeliveries: 'Avisos pelo Telegram', bootstrapProvenance: 'Origem da carga inicial',
  } },
]

export interface ResetLoss { title: string; total: number; items: { label: string; count: number }[] }

/** Só o que existe de fato. Uma tabela nova sem nome ainda aparece, em "Outros registros". */
export function resetLosses(counts: Record<string, number>): ResetLoss[] {
  const known = new Set(resetGroups.flatMap(group => Object.keys(group.items)))
  const unknown = Object.entries(counts).filter(([key]) => !known.has(key)).reduce((sum, [, count]) => sum + count, 0)
  const groups = resetGroups.map(group => ({ title: group.title, items: Object.entries(group.items).map(([key, label]) => ({ label, count: counts[key] ?? 0 })).filter(item => item.count > 0) }))
  return [...groups, { title: 'Outros registros', items: unknown > 0 ? [{ label: 'Registros internos', count: unknown }] : [] }]
    .filter(group => group.items.length > 0).map(group => ({ ...group, total: group.items.reduce((sum, item) => sum + item.count, 0) }))
}
