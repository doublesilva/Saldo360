import { cleanup, fireEvent, render, screen as page, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ScreenBoundary } from './components/ScreenBoundary'
import { loadOrReload, preloadAll, screen } from './screenLoading'

const Agenda = ({ title }: { title: string }) => { const [text, setText] = useState(''); return <><h2>{title}</h2><input aria-label="Nota" value={text} onChange={event => setText(event.target.value)} /></> }
const missing = () => Promise.reject(new TypeError('Failed to fetch dynamically imported module'))
const server = (answer: () => Promise<Response>) => { const fetch = vi.fn(answer); vi.stubGlobal('fetch', fetch); return fetch }

beforeEach(() => window.sessionStorage.clear())
afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.useRealTimers() })

describe('tela em arquivo próprio', () => {
  it('baixa o arquivo só ao abrir, com aviso, e depois aparece na hora', async () => {
    const load = vi.fn(async () => Agenda); const { View } = screen(load)
    expect(load).not.toHaveBeenCalled()
    const first = render(<ScreenBoundary><View title="Agenda" /></ScreenBoundary>)
    expect(page.getByRole('status').textContent).toBe('Abrindo a tela…')
    expect(await page.findByRole('heading', { name: 'Agenda' })).toBeTruthy()
    first.unmount(); render(<ScreenBoundary><View title="Agenda" /></ScreenBoundary>)
    expect(page.getByRole('heading', { name: 'Agenda' })).toBeTruthy()
    expect(load).toHaveBeenCalledTimes(1)
  })

  it('o que foi digitado continua quando a tela é redesenhada depois de baixada', async () => {
    const { View } = screen(async () => Agenda)
    const view = render(<ScreenBoundary><View title="Agenda" /></ScreenBoundary>)
    fireEvent.change(await page.findByLabelText('Nota'), { target: { value: 'rascunho' } })
    view.rerender(<ScreenBoundary><View title="Agenda de outubro" /></ScreenBoundary>)
    expect(page.getByRole('heading', { name: 'Agenda de outubro' })).toBeTruthy()
    expect((page.getByLabelText('Nota') as HTMLInputElement).value).toBe('rascunho')
  })

  it('adiantar é sequencial, para na primeira falha e não recarrega a página nem consulta o servidor', async () => {
    const fetch = server(async () => new Response()); const order: string[] = []
    const item = (name: string, ok = true) => screen(async () => { order.push(name); if (!ok) throw new Error('rede'); return Agenda })
    await preloadAll([item('a'), item('b', false), item('c')])
    expect(order).toEqual(['a', 'b']); expect(fetch).not.toHaveBeenCalled()
  })
})

describe('arquivo da tela não existe mais (aba aberta durante um deploy)', () => {
  it('com o servidor respondendo, recarrega uma vez; se falhar de novo, devolve o erro', async () => {
    server(async () => new Response()); const reload = vi.fn()
    void loadOrReload(missing, reload)
    await waitFor(() => expect(reload).toHaveBeenCalledTimes(1))
    await expect(loadOrReload(missing, reload)).rejects.toThrow('Failed to fetch')
    expect(reload).toHaveBeenCalledTimes(1)
  })

  it('outro deploy, mais tarde, pode recarregar de novo', async () => {
    server(async () => new Response()); const reload = vi.fn(); const now = vi.spyOn(Date, 'now').mockReturnValue(1_000_000)
    void loadOrReload(missing, reload); await waitFor(() => expect(reload).toHaveBeenCalledTimes(1))
    now.mockReturnValue(1_000_000 + 61_000)
    void loadOrReload(missing, reload); await waitFor(() => expect(reload).toHaveBeenCalledTimes(2))
  })

  it('sem conexão ou com o servidor fora, não recarrega: a página aberta continua no lugar', async () => {
    const reload = vi.fn()
    server(() => Promise.reject(new TypeError('offline'))); await expect(loadOrReload(missing, reload)).rejects.toThrow('Failed to fetch')
    server(async () => new Response('', { status: 502 })); await expect(loadOrReload(missing, reload)).rejects.toThrow('Failed to fetch')
    expect(reload).not.toHaveBeenCalled()
  })

  it('o erro fica só na área da tela, com saída, e não passa para a próxima', async () => {
    server(() => Promise.reject(new TypeError('offline'))); vi.spyOn(console, 'error').mockImplementation(() => {})
    const broken = screen<{ title: string }>(missing); const good = screen(async () => Agenda)
    const view = render(<><nav>Menu</nav><ScreenBoundary key="a"><broken.View title="Agenda" /></ScreenBoundary></>)
    expect((await page.findByRole('alert')).textContent).toContain('Não foi possível abrir esta tela')
    expect(page.getByRole('button', { name: 'Recarregar a página' })).toBeTruthy(); expect(page.getByText('Menu')).toBeTruthy()
    view.rerender(<><nav>Menu</nav><ScreenBoundary key="b"><good.View title="Metas" /></ScreenBoundary></>)
    expect(await page.findByRole('heading', { name: 'Metas' })).toBeTruthy(); expect(page.queryByRole('alert')).toBeNull()
  })
})
