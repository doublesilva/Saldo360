using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.WebUtilities;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Queda na comunicação com o provedor durante o callback: o login recomeça sozinho uma única vez.
/// Respostas do provedor e falhas de validação nunca são repetidas.
/// </summary>
[Trait("Category", "CORE")]
[Trait("Area", "Security")]
public sealed class LoginNetworkRetryTests : ApiTestBase
{
    private const string Subject = "usuario-nova-tentativa";
    private const string ReturnUrl = "/?competencia=2027-01";
    private const string SensitiveMessage = "falha em https://auth.test.invalid/token?code=CODIGO-FICTICIO";

    public LoginNetworkRetryTests()
    {
        Factory.OidcProvider.IdTokenClaims["sub"] = Subject;
        Factory.OidcProvider.UserInfo["sub"] = Subject;
    }

    [Fact]
    public async Task NetworkFailure_RestartsLoginOnce_AndReturnsToTheOriginalPage()
    {
        FailTokenRequests(1);
        var start = await StartAsync();

        var firstCallback = await CallbackAsync(start, "code=primeiro-code");

        Assert.False(HasCookie(firstCallback, SessionCookieName));
        var retry = ReadLoginStart(firstCallback);
        Assert.StartsWith(FakeOidcProvider.AuthorizationEndpoint, retry.Location.ToString());
        foreach (var parameter in new[] { "state", "nonce", "code_challenge" })
        {
            Assert.NotEqual(start.Parameters[parameter], retry.Parameters[parameter]);
        }

        var secondCallback = await CallbackAsync(retry, "code=segundo-code");

        Assert.Equal(ReturnUrl, secondCallback.Headers.Location!.ToString());
        Assert.Equal(Subject, (await GetMeAsync(FindCookie(secondCallback, SessionCookieName))).Subject);

        var entry = Assert.Single(Factory.Logs.Entries, e => e.Contains("Login OIDC"));
        Assert.Contains("nova tentativa automática", entry);
        Assert.Contains("Motivo: provedor_inacessivel:ConnectionError/ConnectionReset.", entry);
        Assert.DoesNotContain(Factory.Logs.Entries, e => e.Contains("CODIGO-FICTICIO"));
    }

    [Fact]
    public async Task SecondNetworkFailure_ShowsTheError_WithoutLooping()
    {
        FailTokenRequests(2);
        var retry = ReadLoginStart(await CallbackAsync(await StartAsync(), "code=primeiro-code"));

        var callback = await CallbackAsync(retry, "code=segundo-code");

        AssertLoginFailed(callback);
        Assert.Equal(2, Factory.OidcProvider.Requests.Count(r => r.Path == "/token"));
        Assert.Single(Factory.Logs.Entries, e => e.Contains("Login OIDC não concluído"));
    }

    [Fact]
    public async Task ProviderErrorResponse_IsNotRetried()
    {
        Factory.OidcProvider.TokenError = new Dictionary<string, object> { ["error"] = "invalid_grant" };

        AssertLoginFailed(await CallbackAsync(await StartAsync(), "code=code-de-teste"));
    }

    [Fact]
    public async Task AccessDenied_IsNotRetried()
    {
        AssertLoginFailed(await CallbackAsync(await StartAsync(), "error=access_denied"));
    }

    [Fact]
    public async Task InvalidIdToken_IsNotRetried()
    {
        var start = await StartAsync();
        Factory.OidcProvider.Nonce = "nonce-de-outro-login";

        AssertLoginFailed(await CallbackAsync(start, "code=code-de-teste"));
    }

    [Fact]
    public async Task UserInfoHttpError_IsNotRetried_AndLogsTheStatus()
    {
        // O handler também lança HttpRequestException aqui, mas o provedor respondeu: não é queda de comunicação.
        Factory.OidcProvider.UserInfoError = HttpStatusCode.Unauthorized;

        AssertLoginFailed(await CallbackAsync(await StartAsync(), "code=code-de-teste"));
        Assert.Single(Factory.Logs.Entries, e => e.Contains("Motivo: provedor_inacessivel:http_401."));
    }

    private Task<LoginStart> StartAsync() => StartLoginAsync(
        new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString("/auth/login", "returnUrl", ReturnUrl)));

    private void FailTokenRequests(int count)
    {
        for (var i = 0; i < count; i++)
        {
            Factory.OidcProvider.TokenNetworkFailures.Enqueue(new HttpRequestException(
                HttpRequestError.ConnectionError, SensitiveMessage,
                new IOException(SensitiveMessage, new SocketException((int)SocketError.ConnectionReset))));
        }
    }

    private static void AssertLoginFailed(HttpResponseMessage callback)
    {
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.StartsWith("/?login=failed&ref=", callback.Headers.Location!.ToString());
        Assert.False(HasCookie(callback, SessionCookieName));
    }
}
