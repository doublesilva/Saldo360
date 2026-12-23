import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react'
import type { CategoryType, FinancialCategory } from '../api/categories'
import { categoryPath, isAvailable, matchesSearch, selectableCategories } from '../categoryTree'

/**
 * Escolha de categoria com busca: ao abrir, a lista mostra as disponíveis do tipo (mais a que o registro já usa) e digitar filtra por qualquer parte de
 * "Categoria / Subcategoria", sem depender de acento. Só escolher na lista muda o valor: texto digitado e não escolhido é descartado ao fechar.
 * A lista abre no fluxo da página (não flutua), para não ser cortada dentro de tabelas e diálogos com rolagem.
 */
export function CategorySelect({ id, label, categories, type, keepId, value, onChange, emptyLabel, clearable = false, required = false, disabled = false, invalid = false, describedBy }: {
  id?: string
  /** Nome do campo para leitores de tela quando não há <label htmlFor>. */
  label?: string
  categories: FinancialCategory[]
  type: CategoryType
  keepId?: string | null
  value: string
  onChange: (categoryId: string) => void
  /** Texto sem escolha. Com `clearable`, também é a primeira opção da lista. */
  emptyLabel: string
  clearable?: boolean
  required?: boolean
  disabled?: boolean
  invalid?: boolean
  describedBy?: string
}) {
  const generatedId = useId()
  const inputId = id ?? generatedId
  const listId = `${inputId}-options`
  const [open, setOpen] = useState(false)
  const [search, setSearch] = useState('')
  const [active, setActive] = useState(-1)
  const root = useRef<HTMLDivElement>(null)
  const input = useRef<HTMLInputElement>(null)

  const all = selectableCategories(categories, type, keepId).map((category) => ({ id: category.id, text: categoryPath(category) + (isAvailable(category) ? '' : ' — inativa') }))
  const current = all.find((option) => option.id === value)?.text ?? ''
  const found = all.filter((option) => matchesSearch(option.text, search))
  const options = clearable && !search.trim() ? [{ id: '', text: emptyLabel }, ...found] : found
  const activeId = open && options[active] ? `${listId}-${active}` : undefined

  const close = () => { setOpen(false); setSearch(''); setActive(-1) }
  const show = () => {
    if (open || disabled) return
    setOpen(true)
    setActive(options.findIndex((option) => option.id === value))
  }
  const choose = (categoryId: string) => {
    close()
    if (categoryId !== value) onChange(categoryId)
  }

  // Fecha no clique (e não ao apertar o botão): fechar antes moveria a página e o clique cairia fora do botão pretendido.
  useEffect(() => {
    if (!open) return
    const outside = (event: MouseEvent) => { if (!root.current?.contains(event.target as Node)) close() }
    document.addEventListener('click', outside, true)
    return () => document.removeEventListener('click', outside, true)
  }, [open])

  useEffect(() => { if (activeId) document.getElementById(activeId)?.scrollIntoView?.({ block: 'nearest' }) }, [activeId])
  useEffect(() => { input.current?.setCustomValidity(required && !value ? 'Escolha uma categoria da lista.' : '') }, [required, value])

  const onKeyDown = (event: KeyboardEvent) => {
    if (!open) {
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') { event.preventDefault(); show() }
      return
    }
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      if (options.length === 0) return
      const step = event.key === 'ArrowDown' ? 1 : -1
      setActive(active < 0 ? (step > 0 ? 0 : options.length - 1) : (active + step + options.length) % options.length)
    } else if (event.key === 'Enter') {
      event.preventDefault() // com a lista aberta, Enter escolhe; não envia o formulário
      if (options[active]) choose(options[active].id)
    } else if (event.key === 'Escape') {
      event.preventDefault()
      event.stopPropagation()
      close()
    } else if (event.key === 'Tab') close()
  }

  return (
    <div className="category-select" ref={root}>
      <input ref={input} id={inputId} type="text" role="combobox" autoComplete="off" aria-label={label} aria-expanded={open} aria-controls={open ? listId : undefined}
        aria-autocomplete="list" aria-activedescendant={activeId} aria-required={required || undefined} aria-invalid={invalid || undefined} aria-describedby={describedBy}
        disabled={disabled} value={open ? search : current} placeholder={open ? 'Buscar categoria' : emptyLabel}
        onClick={show} onKeyDown={onKeyDown}
        onChange={(event) => { setOpen(true); setSearch(event.target.value); setActive(event.target.value.trim() ? 0 : -1) }} />
      {open && options.length > 0 && (
        <ul id={listId} role="listbox" aria-label="Categorias" className="category-select__list" onMouseDown={(event) => event.preventDefault()}>
          {options.map((option, index) => (
            <li key={option.id} id={`${listId}-${index}`} role="option" aria-selected={option.id === value}
              className={index === active ? 'category-select__option category-select__option--active' : 'category-select__option'} onClick={() => choose(option.id)}>
              {option.text}
            </li>
          ))}
        </ul>
      )}
      {open && options.length === 0 && <p className="meta" role="status">{search.trim() ? `Nenhuma categoria com “${search.trim()}”.` : 'Nenhuma categoria disponível.'}</p>}
    </div>
  )
}
