import type { AccountBalance, AccountProjection, FinancialAccount } from '../api/accounts'
import type { AccountLinkDetail } from '../api/pluggyIntegration'
import { formatBrlDecimal, formatDate, isNegativeDecimal } from '../money'
import { dateTime } from './monthlyPlanText'

/** Números de uma conta já carregados pelo detalhe (saldo realizado, projeção e integração): a tabela só os reúne, sem outra consulta. */
export interface AccountFigures { balance?: AccountBalance | null; projection?: AccountProjection | null; link?: AccountLinkDetail }

const loading = <span className="meta">…</span>
const unavailable = <span className="meta">Indisponível</span>
const amount = (value: string) => <span className={isNegativeDecimal(value) ? 'amount amount--negative' : 'amount'}>{formatBrlDecimal(value)}</span>

/** Saldo calculado: nas contas integradas, o mesmo da conciliação (par coerente com a diferença); nas manuais, o saldo realizado de hoje. */
function calculated(figures: AccountFigures) {
  const reconciliation = figures.link?.link.kind === 'Bank' ? figures.link.reconciliation : null
  if (reconciliation) return reconciliation.calculatedBalance !== null ? amount(reconciliation.calculatedBalance) : unavailable
  if (figures.balance === undefined) return loading
  return figures.balance?.balance != null ? amount(figures.balance.balance) : unavailable
}

/** Os cinco números do resumo de uma conta, os mesmos na tabela e no celular. */
function summaryOf(account: FinancialAccount, current: AccountFigures) {
  const link = current.link
  const reconciliation = link?.link.kind === 'Bank' ? link.reconciliation : null
  const projection = current.projection
  return {
    bank: account.integration
      ? link ? <>{link.reconciliation.observedBalance !== null ? amount(link.reconciliation.observedBalance) : unavailable}
        {link.reconciliation.observedAt && <small>em {dateTime(link.reconciliation.observedAt)}</small>}</> : loading
      : <span className="meta">—</span>,
    calculated: calculated(current),
    difference: reconciliation
      ? reconciliation.difference === null ? unavailable : reconciliation.difference === '0.00' ? <span className="meta">Confere</span> : amount(reconciliation.difference)
      : <span className="meta">—</span>,
    projection: projection === undefined ? loading : projection?.projectedBalance != null ? amount(projection.projectedBalance) : unavailable,
    synced: account.integration ? link ? link.link.lastSyncedAt ? dateTime(link.link.lastSyncedAt) : 'Nunca sincronizada' : loading : <span className="meta">Manual</span>,
  }
}

/** Resumo de uma conta no celular: os mesmos números da tabela, dentro do cartão da conta. */
export function AccountSummary({ account, figures = {}, through }: { account: FinancialAccount; figures?: AccountFigures; through: string }) {
  const summary = summaryOf(account, figures)
  return <dl className="account__details account__summary" aria-label={`Resumo de ${account.name}`}>
    {account.integration && <div><dt>Saldo do banco</dt><dd>{summary.bank}</dd></div>}
    <div><dt>Saldo calculado</dt><dd>{summary.calculated}</dd></div>
    {account.integration && <div><dt>Diferença</dt><dd>{summary.difference}</dd></div>}
    <div><dt>Projeção até {formatDate(through)}</dt><dd>{summary.projection}</dd></div>
    {account.integration && <div><dt>Sincronização</dt><dd>{summary.synced}</dd></div>}
  </dl>
}

/**
 * Contas no modelo F2: uma linha por conta com o saldo do banco, o saldo calculado, a diferença, a projeção e a sincronização.
 * A conciliação e as ações técnicas ficam no detalhe de cada conta, logo abaixo.
 */
export function AccountsTable({ accounts, figures, through, onOpen }: {
  accounts: FinancialAccount[]; figures: Record<string, AccountFigures>; through: string; onOpen: (accountId: string) => void
}) {
  return <div className="account-table__scroll"><table className="account-table">
    <thead><tr>
      <th scope="col">Conta</th><th scope="col" className="account-table__amount">Saldo do banco</th><th scope="col" className="account-table__amount">Saldo calculado</th>
      <th scope="col" className="account-table__amount">Diferença</th><th scope="col" className="account-table__amount">Projeção até {formatDate(through)}</th>
      <th scope="col">Sincronização</th><th scope="col"><span className="visually-hidden">Detalhe</span></th>
    </tr></thead>
    <tbody>{accounts.map((account) => {
      const summary = summaryOf(account, figures[account.id] ?? {})
      return <tr key={account.id} className={account.isActive ? undefined : 'account-table__row--inactive'}>
        <th scope="row"><span className="account-table__name">{account.name}</span>
          <small>{account.financialScope}{account.isPrimary ? ' · Conta principal' : ''}{account.isActive ? '' : ' · Inativa'}</small></th>
        <td className="account-table__amount">{summary.bank}</td>
        <td className="account-table__amount">{summary.calculated}</td>
        <td className="account-table__amount">{summary.difference}</td>
        <td className="account-table__amount">{summary.projection}</td>
        <td>{summary.synced}</td>
        <td><button type="button" className="account-table__open" aria-label={`Detalhes de ${account.name}`} onClick={() => onOpen(account.id)}>Detalhes</button></td>
      </tr>
    })}</tbody>
  </table></div>
}
