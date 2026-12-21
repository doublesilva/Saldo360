import { useState, type MouseEvent, type ReactNode } from 'react'

export interface ListColumn<T> {
  header: string
  cell: (item: T) => ReactNode
  /** Valor monetário: alinhado à direita no computador e ao lado do nome no celular. Os demais vão para a segunda linha no celular. */
  amount?: boolean
}

const PAGE_SIZE = 25

/**
 * Lista financeira: tabela no computador; no celular, duas linhas (nome e valor; o resto separado por "·"). A linha inteira abre o detalhe; o nome é o botão
 * que faz o mesmo pelo teclado. O cabeçalho diz quantos itens o filtro mostra (e o total, quando o servidor o fornece). Vinte e cinco itens por página.
 */
export function FinancialList<T>({ label, nameHeader, items, rowKey, name, detail, columns, selectedKey, onOpen, count, total }: {
  label: string; nameHeader: string; items: T[]; rowKey: (item: T) => string; name: (item: T) => string; detail?: (item: T) => ReactNode; columns: ListColumn<T>[]
  selectedKey?: string | null; onOpen: (item: T) => void; count: (quantity: number) => string; total?: ReactNode
}) {
  const [requestedPage, setPage] = useState(0)
  const pages = Math.max(1, Math.ceil(items.length / PAGE_SIZE))
  const page = Math.min(requestedPage, pages - 1)
  const first = page * PAGE_SIZE
  const shown = items.slice(first, first + PAGE_SIZE)
  // Um clique em controle da linha (botão, campo, menu) é dele; no resto da linha abre o detalhe.
  const rowClick = (event: MouseEvent, item: T) => { if (!(event.target as HTMLElement).closest('button, a, input, select, textarea, label, [role="menu"]')) onOpen(item) }
  return <div className="financial-list">
    <div className="financial-list__head"><p>{count(items.length)}</p>{total}</div>
    <div className="financial-list__scroll"><table className="financial-list__table" aria-label={label}>
      <thead><tr><th scope="col">{nameHeader}</th>{columns.map(column => <th key={column.header} scope="col" className={column.amount ? 'financial-list__amount' : undefined}>{column.header}</th>)}</tr></thead>
      <tbody>{shown.map(item => { const key = rowKey(item); const selected = selectedKey === key
        return <tr key={key} className={selected ? 'financial-list__row financial-list__row--selected' : 'financial-list__row'} onClick={event => rowClick(event, item)}>
          <th scope="row" className="financial-list__name"><button type="button" className="financial-list__open" aria-expanded={selected} onClick={() => onOpen(item)}>{name(item)}</button>
            {detail && <small>{detail(item)}</small>}</th>
          {columns.map(column => <td key={column.header} className={column.amount ? 'financial-list__amount' : 'financial-list__meta'}>{column.cell(item)}</td>)}
        </tr> })}</tbody>
    </table></div>
    {pages > 1 && <nav className="financial-list__pages" aria-label={`Páginas de ${label}`}>
      <button type="button" disabled={page === 0} onClick={() => setPage(page - 1)}>Anterior</button>
      <span>{first + 1}–{first + shown.length} de {items.length}</span>
      <button type="button" disabled={page === pages - 1} onClick={() => setPage(page + 1)}>Próxima</button>
    </nav>}
  </div>
}
