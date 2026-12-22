import { useEffect, useState } from 'react'
import type { FamilyDetails } from './api/families'
import { PersonalFinance } from './components/PersonalFinance'
import { InvitePage } from './components/InvitePage'
import { UserMenu } from './components/UserMenu'
import { SessionGate } from './components/SessionGate'
import { InstallApp } from './components/InstallApp'
import { PageInfo } from './components/PageInfo'
import { INVITE_PATH } from './invite'
import { useSession } from './session'
import './App.css'
import './AppShell.css'

function App() {
  const session = useSession()
  // Página do convite (/convite) ou página inicial; sem biblioteca de rotas.
  const [onInvitePage, setOnInvitePage] = useState(() => window.location.pathname === INVITE_PATH)
  const handleInvitationAccepted = (_family: FamilyDetails) => {
    window.history.replaceState(null, '', '/')
    setOnInvitePage(false)
  }

  // A API redireciona para "/?login=failed&ref=<correlação>" quando o login não é concluído.
  const params = new URLSearchParams(window.location.search)
  const financialArea = session.state.kind === 'authenticated' && !onInvitePage
  // O aviso de falha de login só vale enquanto não há sessão: com o usuário autenticado ele é resíduo da URL e aparecia no topo de qualquer tela
  // (inclusive Lançamentos) como se fosse erro da operação em curso. A parte "?login=failed&ref=..." é removida da URL quando a sessão existe.
  const loginFailed = params.get('login') === 'failed' && session.state.kind !== 'authenticated'
  const failureRef = params.get('ref')
  useEffect(() => {
    if (session.state.kind === 'authenticated' && new URLSearchParams(window.location.search).get('login') === 'failed') window.history.replaceState(null, '', window.location.pathname)
  }, [session.state.kind])

  // Com a sessão aberta, a região principal é só o conteúdo da tela (AppShell): menu e barra superior ficam fora dela.
  const Page = financialArea ? 'div' : 'main'
  return (
    // A chave troca o elemento inteiro quando a sessão chega: a tela de entrada e o orçamento são telas diferentes, não a mesma que mudou de lugar.
    <Page key={financialArea ? 'finance' : 'entry'} className={`page${financialArea ? ' page--authenticated' : ''}`}>
      {!financialArea && <header className="page-header">
        <div className="page-header__brand">
          <img className="saldo360-brand" src="/saldo360-brand.png" width={36} height={36} alt="" />
          <div className="page-info-heading">
            <h1>Saldo360</h1>
            <PageInfo key={String(onInvitePage)} title={onInvitePage ? 'o convite' : 'o Saldo360'}>
              <p>{onInvitePage ? 'Entre com a conta que vai receber o convite. Depois de aceitar, você pode consultar a família em Configurações.' : 'Entre para acessar seu orçamento pessoal, acompanhar lançamentos e planejar compromissos.'}</p>
            </PageInfo>
          </div>
        </div>
        {onInvitePage && <UserMenu session={session} />}
        <InstallApp />
      </header>}

      {loginFailed && (
        <p className="notice notice--error" role="alert">
          Não foi possível concluir o login. Tente novamente.
          {failureRef && <> Código de referência: <code>{failureRef}</code></>}
        </p>
      )}

      {onInvitePage ? (
        <InvitePage session={session} onAccepted={handleInvitationAccepted} />
      ) : session.state.kind === 'authenticated' ? (
        <PersonalFinance key={`${session.state.user.issuer}|${session.state.user.subject}`} userArea={<><InstallApp /><UserMenu session={session} /></>} />
      ) : (
        <SessionGate session={session} />
      )}
    </Page>
  )
}

export default App
