// FINUX-30 — natureza do valor sempre em texto (nunca só cor ou posição): saldo próprio, crédito do banco, realizado ou projetado.
export type FinancialKindName = 'own-balance' | 'limit' | 'realized' | 'projected'

const labels: Record<FinancialKindName, string> = {
  'own-balance': 'Saldo próprio',
  limit: 'Limite do banco',
  realized: 'Realizado',
  projected: 'Projetado',
}

export function FinancialKind({ kind }: { kind: FinancialKindName }) {
  return <span className="financial-kind" data-kind={kind}>{labels[kind]}</span>
}
