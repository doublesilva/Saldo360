/* O worker não persiste páginas autenticadas, respostas da API ou dados financeiros. */
self.addEventListener('fetch', event => {
  const request = event.request
  const url = new URL(request.url)
  if (request.mode !== 'navigate' || request.method !== 'GET' || url.origin !== self.location.origin || /^\/(auth|api|signin-oidc|signout-callback-oidc)(\/|$)/.test(url.pathname)) return
  event.respondWith(fetch(request, { cache: 'no-store' }).catch(() => new Response(
    '<!doctype html><html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Saldo360 sem conexão</title><main><h1>Saldo360 sem conexão</h1><p>Quando a conexão voltar, recarregue a página para consultar seus dados.</p></main></html>',
    { status: 503, headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' } },
  )))
})
