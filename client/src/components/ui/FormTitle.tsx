import { useEffect, useRef, type ReactNode } from 'react'

/**
 * Título de formulário que abre no lugar ou ao lado de uma lista (FINUX-32). Recebe o foco ao abrir: sem isso, o botão que abriu some junto com a lista, o foco se perde
 * e o leitor de tela não avisa que há um formulário. Ao fechar, o foco volta a quem abriu ou, se ele não existe mais, ao título da página. Nunca tira o foco de outro lugar.
 */
export function FormTitle({ as: Heading = 'h2', id, children }: { as?: 'h2' | 'h3' | 'h4'; id?: string; children: ReactNode }) {
  const title = useRef<HTMLHeadingElement>(null)
  useEffect(() => {
    const opener = document.activeElement instanceof HTMLElement && document.activeElement !== document.body ? document.activeElement : null
    title.current?.focus()
    return () => {
      requestAnimationFrame(() => {
        if (document.activeElement && document.activeElement !== document.body) return
        const target = opener?.isConnected ? opener : document.querySelector<HTMLElement>('.app-topbar h1')
        target?.focus()
      })
    }
  }, [])
  return <Heading id={id} ref={title} tabIndex={-1}>{children}</Heading>
}
