import { preloadAll, screen } from '../screenLoading'

/*
 * Todas as telas, menos a Visão Geral, ficam em arquivos próprios (FINUX-38): a abertura baixa só o que mostra. A Visão Geral pede as outras quando termina de carregar.
 * Importar uma delas diretamente em outro arquivo da abertura desfaz a divisão; o contrato está em layout-tests/ScreenSplitting.test.ts.
 */
const calendar = screen(() => import('./FinancialCalendar').then(module => module.FinancialCalendarPage))
const transactions = screen(() => import('./Transactions').then(module => module.Transactions))
const accounts = screen(() => import('./Accounts').then(module => module.Accounts))
const cards = screen(() => import('./FinancialCreditCards').then(module => module.FinancialCreditCardsPage))
const transfers = screen(() => import('./Transfers').then(module => module.Transfers))
const planning = screen(() => import('./PlanningHub').then(module => module.PlanningHub))
const budgets = screen(() => import('./FinancialBudgets').then(module => module.FinancialBudgetsPage))
const goals = screen(() => import('./FinancialGoals').then(module => module.FinancialGoals))
const planned = screen(() => import('./Planned').then(module => module.Planned))
const recurrences = screen(() => import('./FinancialRecurrences').then(module => module.FinancialRecurrences))
const debts = screen(() => import('./FinancialDebts').then(module => module.FinancialDebts))
const categories = screen(() => import('./Categories').then(module => module.Categories))
const settings = screen(() => import('./WorkspaceSettings').then(module => module.WorkspaceSettings))
const automation = screen(() => import('./AutomationCenter').then(module => module.AutomationCenter))

export const FinancialCalendarPage = calendar.View
export const Transactions = transactions.View
export const Accounts = accounts.View
export const FinancialCreditCardsPage = cards.View
export const Transfers = transfers.View
export const PlanningHub = planning.View
export const FinancialBudgetsPage = budgets.View
export const FinancialGoals = goals.View
export const Planned = planned.View
export const FinancialRecurrences = recurrences.View
export const FinancialDebts = debts.View
export const Categories = categories.View
export const WorkspaceSettings = settings.View
export const AutomationCenter = automation.View

/** Na ordem de uso mais provável depois da abertura. */
export const preloadScreens = () => preloadAll([calendar, transactions, accounts, cards, transfers, planning, budgets, goals, planned, recurrences, debts, categories, settings, automation])
