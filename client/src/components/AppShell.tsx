import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Icon, type IconName } from './Icon'
import { PageInfo } from './PageInfo'
import { pageHelp, planningHelp } from '../pageHelp'
import { setValuesHidden, useValuesHidden } from '../privacy'
import type { PlanningTabKey, RouteSection } from '../routing'
import '../InternalPages.css'

/**
 * Menu por pergunta (FINUX-52): nove destinos, cada um com as telas que respondem à mesma pergunta. As telas e os endereços continuam os mesmos;
 * as abas do Planejamento aparecem no destino a que pertencem ("planning:<aba>"). Juntar telas fica para as issues da fase 3.
 */
const navigationGroups = [
  { id: 'overview', label: 'Início', items: [['overview', 'Visão Geral']] },
  { id: 'agenda', label: 'Agenda', items: [['calendar', 'Agenda']] },
  { id: 'transactions', label: 'Lançamentos', items: [['transactions', 'Lançamentos'], ['transfers', 'Transferências']] },
  { id: 'money', label: 'Contas e cartões', items: [['accounts', 'Contas'], ['cards', 'Cartões']] },
  { id: 'budget', label: 'Orçamento', items: [['budgets', 'Orçamento'], ['planning:monthly', 'Plano mensal']] },
  { id: 'commitments', label: 'Compromissos', items: [['planned', 'Previsões'], ['recurrences', 'Recorrências'], ['debts', 'Dívidas']] },
  { id: 'future', label: 'Futuro', items: [['planning:projection', 'Projeção'], ['planning:six', 'Seis meses'], ['planning:scenarios', 'Cenários']] },
  { id: 'goals', label: 'Objetivos', items: [['goals', 'Objetivos']] },
  { id: 'adjustments', label: 'Ajustes', items: [['categories', 'Categorias'], ['planning:calendar', 'Dias úteis'], ['settings', 'Configurações']] },
] as const

type NavigationGroup = { id: string; label: string; items: readonly (readonly [string, string])[] }
/** Barra inferior do celular: quatro atalhos diretos e "Mais", que abre o menu no destino atual. */
const bottomBar: readonly { id: string; label: string; icon: IconName; target?: string }[] = [
  { id: 'overview', label: 'Início', icon: 'home', target: 'overview' }, { id: 'agenda', label: 'Agenda', icon: 'calendar', target: 'calendar' },
  { id: 'transactions', label: 'Lançamentos', icon: 'swap', target: 'transactions' }, { id: 'budget', label: 'Orçamento', icon: 'target', target: 'budgets' },
  { id: 'more', label: 'Mais', icon: 'more' },
]
/** Destino da tela aberta: no Planejamento, a aba decide (sem aba, o plano mensal). */
const currentTarget = (section: RouteSection, planningTab?: PlanningTabKey) => section === 'planning' ? `planning:${planningTab ?? 'monthly'}` : section

export function AppShell({ section, planningTab, onNavigate, workspaceName, controls, actions, userArea, automation, children }: {
  section: RouteSection; planningTab?: PlanningTabKey
  /** Recebe uma seção ou "planning:<aba>". */
  onNavigate: (target: string) => void; workspaceName: string
  controls?: ReactNode; actions?: ReactNode; userArea?: ReactNode; automation?: boolean; children: ReactNode
}) {
  // "Automação" (central Pluggy + agente de IA) só aparece quando a integração está habilitada para este usuário.
  const groups: readonly NavigationGroup[] = navigationGroups.map(group => group.id === 'adjustments' && automation ? { ...group, items: [...group.items, ['automation', 'Automação'] as const] } : group)
  const target = currentTarget(section, planningTab)
  const activeGroup = groups.find(group => group.items.some(([id]) => id === target)) ?? groups[0]
  const hidden = useValuesHidden()
  const [open, setOpen] = useState(false)
  const [mobile, setMobile] = useState(() => window.matchMedia?.('(max-width: 60rem)').matches ?? false)
  const [expandedGroup, setExpandedGroup] = useState(activeGroup.id)
  // Mudou de destino: abre a lista dele. É feito no próprio desenho, e não depois dele, para nunca desfazer um clique dado logo na abertura.
  const [followedGroup, setFollowedGroup] = useState(activeGroup.id)
  if (followedGroup !== activeGroup.id) { setFollowedGroup(activeGroup.id); setExpandedGroup(activeGroup.id) }
  const toggle = useRef<HTMLButtonElement>(null)
  const menuTrigger = useRef<HTMLButtonElement | null>(null)
  const sidebar = useRef<HTMLElement>(null)
  const heading = useRef<HTMLHeadingElement>(null)
  // Abertura da tela (link direto, recarga ou volta do login): o foco vai ao título, a menos que algo já tenha recebido foco.
  useEffect(() => { if (!document.activeElement || document.activeElement === document.body) heading.current?.focus() }, [])
  const title = groups.flatMap(group => [...group.items]).find(([id]) => id === target)?.[1] ?? 'Visão Geral'
  // Cada tela tem o próprio nome na aba e no histórico; o leitor de tela anuncia esse nome ao abrir a página.
  useEffect(() => { document.title = `${title} · Saldo360`; return () => { document.title = 'Saldo360' } }, [title])
  const go = (id: string) => { onNavigate(id); setOpen(false); requestAnimationFrame(() => heading.current?.focus()) }
  const close = () => { setOpen(false); requestAnimationFrame(() => (menuTrigger.current?.isConnected ? menuTrigger.current : toggle.current)?.focus()) }
  useEffect(() => {
    if (!window.matchMedia) return
    const viewport = window.matchMedia('(max-width: 60rem)')
    const onResize = () => { setMobile(viewport.matches); if (!viewport.matches) setOpen(false) }
    viewport.addEventListener('change', onResize)
    return () => viewport.removeEventListener('change', onResize)
  }, [])
  useEffect(() => {
    if (!open) return
    const previous = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    const target = sidebar.current?.querySelector<HTMLButtonElement>('[aria-current="page"]')
      ?? sidebar.current?.querySelector<HTMLButtonElement>('.app-sidebar__close')
    target?.focus()
    return () => { document.body.style.overflow = previous }
  }, [open])
  return <div className="app-shell" data-values-hidden={hidden || undefined}>
    <a className="skip-link" href="#finance-content">Ir para o conteúdo</a>
    {open && <button type="button" className="app-shell__scrim" aria-label="Fechar menu lateral" onClick={close} />}
    <aside ref={sidebar} id="finance-sidebar" className={`app-sidebar${open ? ' app-sidebar--open' : ''}`} role={open ? 'dialog' : undefined} aria-modal={open || undefined} aria-label="Menu lateral" onKeyDown={event => {
      if (!open) return
      if (event.key === 'Escape') { event.preventDefault(); close() }
      if (event.key === 'Tab') {
        const buttons = sidebar.current?.querySelectorAll<HTMLButtonElement>('button:not(:disabled)')
        if (!buttons?.length) return
        const first = buttons[0], last = buttons[buttons.length - 1]
        if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus() }
        else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus() }
      }
    }}>
      <div className="app-sidebar__brand"><img className="saldo360-brand" src="/saldo360-brand.png" width={36} height={36} alt="" /><strong>Saldo360</strong><button className="app-sidebar__close" type="button" onClick={close} aria-label="Fechar navegação">×</button></div>
      <nav aria-label="Navegação do orçamento pessoal">{groups.map(group => {
        const active = group.id === activeGroup.id
        // Destino de uma tela só: o próprio destino leva à tela. Com mais telas, abre e fecha a lista (só a do destino atual começa aberta).
        if (group.items.length === 1) {
          const [id] = group.items[0]
          return <section className="app-sidebar__group" data-active={active || undefined} key={group.id}>
            <button className="app-sidebar__group-toggle app-sidebar__destination" type="button" aria-current={target === id ? 'page' : undefined} onClick={() => go(id)}>
              <span>{group.label}</span>
            </button>
          </section>
        }
        const expanded = expandedGroup === group.id
        const itemsId = `finance-nav-${group.id}`
        return <section className="app-sidebar__group" data-active={active || undefined} key={group.id}>
          <button className="app-sidebar__group-toggle" type="button" aria-label={`Área ${group.label}`} aria-expanded={expanded} aria-controls={itemsId} aria-current={active ? 'location' : undefined}
            onClick={() => setExpandedGroup(current => current === group.id ? '' : group.id)}>
            <span>{group.label}</span><span aria-hidden="true" className="app-sidebar__chevron">⌄</span>
          </button>
          {expanded && <div id={itemsId} className="app-sidebar__items">{group.items.map(([id, label]) => <button key={id} type="button" aria-current={target === id ? 'page' : undefined} onClick={() => go(id)}>
            <span className="nav-marker" aria-hidden="true" />{label}
          </button>)}</div>}
        </section>
      })}</nav>
      <div className="app-sidebar__workspace"><span className="meta">Orçamento pessoal</span><strong>{workspaceName}</strong><small>Privado · somente você</small></div>
      {/* No celular o usuário e o "Sair" ficam no menu (Mais): o cabeçalho cabe em uma linha. */}
      {mobile && userArea && <div className="app-sidebar__user">{userArea}</div>}
    </aside>
    <div className="app-shell__main" inert={open}>
      <header className="app-topbar"><div className="app-topbar__title"><button ref={toggle} className="app-menu-toggle" type="button" aria-label="Abrir menu lateral" aria-controls="finance-sidebar" aria-expanded={open} onClick={event => { menuTrigger.current = event.currentTarget; setExpandedGroup(activeGroup.id); setOpen(true) }}>☰</button><img className="saldo360-brand app-topbar__brand" src="/saldo360-brand.png" width={26} height={26} alt="" /><div className="page-info-heading"><h1 ref={heading} tabIndex={-1}>{title}</h1><PageInfo key={target} title={title}><p>{section === 'planning' ? planningHelp[planningTab ?? 'monthly'] : pageHelp[section]}</p></PageInfo></div></div><div className="app-topbar__user">{actions && <div className="app-topbar__actions">{actions}</div>}<button type="button" className="app-privacy-toggle" aria-label="Ocultar valores" aria-pressed={hidden} title={hidden ? 'Mostrar valores' : 'Ocultar valores'} onClick={() => setValuesHidden(!hidden)}><Icon name={hidden ? 'eyeOff' : 'eye'} /></button>{!mobile && userArea}</div><div className="app-topbar__controls">{controls}</div></header>
      <main id="finance-content" tabIndex={-1} className={section === 'overview' ? 'app-content' : 'app-content internal-page'}>{children}</main>
      {mobile && <nav className="app-bottom-nav" aria-label="Atalhos da navegação" aria-hidden={open || undefined}>{bottomBar.map(shortcut => {
        const current = shortcut.target ? shortcut.id === activeGroup.id : !bottomBar.some(other => other.id === activeGroup.id)
        return <button key={shortcut.id} type="button" aria-current={current ? 'location' : undefined}
          onClick={event => {
            if (shortcut.target) go(shortcut.target)
            else { menuTrigger.current = event.currentTarget; setExpandedGroup(activeGroup.id); setOpen(true) }
          }}><Icon name={shortcut.icon} />{shortcut.label}</button>
      })}</nav>}
    </div>
  </div>
}
