import type { OverviewReconciliation as Reconciliation } from '../../api/overview'
import { Tag } from '../ui/Tag'
import { formatDate } from '../../money'
import { money } from './overviewText'

const hasDifference = (value: string) => /[1-9]/.test(value)

/** Saldo do banco × saldo calculado, conta a conta, cada uma na data informada pelo seu banco. Só leitura: a diferença aparece como está, com a causa quando há evidência exata. */
export function OverviewReconciliation({ reconciliation }: { reconciliation: Reconciliation | null | undefined }) {
  const accounts = reconciliation?.byAccount ?? []
  if (accounts.length === 0) return null
  return <section className="ov-reconciliation" aria-labelledby="ov-reconciliation-title">
    <h4 id="ov-reconciliation-title">Saldo do banco e saldo calculado por conta</h4>
    <ul>{accounts.map(account => {
      const differs = hasDifference(account.difference)
      const pending = account.explainedByPending
      return <li key={account.accountId}>
        <p className="ov-reconciliation__head"><strong>{account.name}</strong><span className="ov-meta">Posição de {formatDate(account.cutoffDate)}</span>
          <Tag tone={differs ? 'warning' : 'neutral'}>{!differs ? 'Confere' : pending ? 'Diferença explicada' : 'Diferença em aberto'}</Tag></p>
        <dl>
          <div><dt>Banco</dt><dd className="ov-mono">{money(account.bank)}</dd></div>
          <div><dt>Calculado</dt><dd className="ov-mono">{money(account.calculated)}</dd></div>
          <div><dt>Diferença</dt><dd className="ov-mono">{money(account.difference)}</dd></div>
        </dl>
        {pending && <p className="ov-note">O banco já descontou do saldo “{pending.description}”, de {formatDate(pending.date)}, no valor de {money(pending.amount)}, mas ainda mostra esse débito como pendente. Nada foi ajustado.</p>}
      </li>
    })}</ul>
  </section>
}
