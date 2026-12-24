namespace Saldo360.Tests.Infrastructure;

[Trait("Category", "INFRA")]
[Trait("Area", "Infrastructure")]
public sealed class ProductionDeploymentContractTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void ApiProxyAllowsSlowSyncAndAiCallsAndNeverReplaysAPaidRequest()
    {
        var nginx = File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "nginx.conf"));
        var api = nginx[nginx.IndexOf("location ^~ /api/", StringComparison.Ordinal)..];
        api = api[..api.IndexOf('}')];
        Assert.Contains("proxy_read_timeout 240s;", api);
        Assert.Contains("proxy_send_timeout 240s;", api);
        Assert.Contains("proxy_next_upstream off;", api);
    }

    [Fact]
    public void TheSpaEntryIsAlwaysRevalidatedAndOnlyHashedAssetsAreCachedForever()
    {
        // Sem Cache-Control, o navegador reutiliza o index.html por heurística e continua abrindo a versão anterior depois do deploy.
        var nginx = File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "nginx.conf"));
        string Block(string location) { var block = nginx[nginx.IndexOf(location, StringComparison.Ordinal)..]; return block[..block.IndexOf('}')]; }
        Assert.Contains("add_header Cache-Control \"no-cache\" always;", Block("location = /index.html"));
        var assets = Block("location ^~ /assets/");
        Assert.Contains("immutable", assets);
        Assert.Contains("try_files $uri =404;", assets); // arquivo de versão antiga que não existe mais não vira index.html com cache eterno
    }

    [Fact]
    public void OnlyTheStaticAssetsAreCompressed()
    {
        // Atrás do Caddy toda requisição traz "Via": sem gzip_proxied o arquivo sai sem compressão. As respostas da API ficam fora (dado do usuário).
        var nginx = File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "nginx.conf"));
        var assets = nginx[nginx.IndexOf("location ^~ /assets/", StringComparison.Ordinal)..];
        assets = assets[..assets.IndexOf('}')];
        Assert.Contains("gzip on;", assets);
        Assert.Contains("gzip_proxied any;", assets);
        Assert.Contains("gzip_vary on;", assets);
        Assert.Contains("application/javascript", assets);
        Assert.Contains("text/css", assets);
        Assert.Equal(1, Count(nginx, "gzip on;"));
    }

    [Fact]
    public void ProductionComposeRequiresImmutableImageTag()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "docker-compose.production.yml"));

        Assert.DoesNotContain("SALDO360_IMAGE_TAG:-local", compose, StringComparison.Ordinal);
        Assert.Equal(3, Count(compose, "SALDO360_IMAGE_TAG:?"));
    }

    [Fact]
    public void RetiredCollectionAndDocumentConfigurationIsNotPartOfTheDeployment()
    {
        // R00: coleta por e-mail, Inbox/documentos e contas de serviço saíram; nada disso pode ser (re)ativado pela configuração de produção.
        Assert.False(File.Exists(Path.Combine(RepositoryRoot, "docker-compose.collectors.yml")));
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "docker-compose.production.yml"));
        var deploy = File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "server", "deploy-saldo360"));
        var environment = File.ReadAllText(Path.Combine(RepositoryRoot, ".env.production.example"));
        foreach (var retired in new[] { "FinancialEmailImport", "FinancialDocuments", "FinancialDocumentClassification", "ServiceBill", "ServiceAccounts__", "DocumentaryImport", "gmail", "collectors" })
        {
            Assert.DoesNotContain(retired, compose, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(retired, deploy, StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain("SERVICE_BILL_", environment, StringComparison.Ordinal);
        Assert.DoesNotContain("FINANCIAL_DOCUMENT_CLASSIFICATION", environment, StringComparison.Ordinal);
        // O agente de IA continua configurável e desligado por padrão.
        Assert.Contains("AI_AGENT_ENABLED=false", environment, StringComparison.Ordinal);
        Assert.Contains("AiAgent__ApiKeyFile", compose, StringComparison.Ordinal);
        // Causa de "Agente indisponível": a classificação tem chave e modelo próprios; o compose precisa repassá-los junto do interruptor do agente.
        Assert.Contains("FinancialClassification__AiEnabled: ${AI_AGENT_ENABLED:-false}", compose, StringComparison.Ordinal);
        Assert.Contains("FinancialClassification__Model: ${AI_AGENT_MODEL:-gpt-4o-mini}", compose, StringComparison.Ordinal);
    }

    [Fact]
    public void ProductionWarmsUpTheOverviewWhenTheApiStarts()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "docker-compose.production.yml"));
        var api = compose[compose.IndexOf("  api:", StringComparison.Ordinal)..compose.IndexOf("  web:", StringComparison.Ordinal)];
        Assert.Contains("OverviewWarmup__Enabled: ${OVERVIEW_WARMUP_ENABLED:-true}", api, StringComparison.Ordinal);
    }

    [Fact]
    public void ProductionKeepsTheMonthlyNetWorthHistory()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "docker-compose.production.yml"));
        var api = compose[compose.IndexOf("  api:", StringComparison.Ordinal)..compose.IndexOf("  web:", StringComparison.Ordinal)];
        Assert.Contains("NetWorthSnapshot__Enabled: ${NET_WORTH_SNAPSHOT_ENABLED:-true}", api, StringComparison.Ordinal);
    }

    [Fact]
    public void PluggyConfigurationReachesTheApiDisabledByDefaultWithoutAnyCredentialInTheRepository()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "docker-compose.production.yml"));
        var environment = File.ReadAllText(Path.Combine(RepositoryRoot, ".env.production.example"));
        var api = compose[compose.IndexOf("  api:", StringComparison.Ordinal)..compose.IndexOf("  web:", StringComparison.Ordinal)];

        Assert.Contains("Pluggy__Enabled: ${PLUGGY_ENABLED:-false}", api, StringComparison.Ordinal);
        Assert.Contains("Pluggy__ImportEnabled: ${PLUGGY_IMPORT_ENABLED:-false}", api, StringComparison.Ordinal);
        Assert.Contains("Pluggy__ClientId: ${PLUGGY_CLIENT_ID:-}", api, StringComparison.Ordinal);
        Assert.Contains("Pluggy__ClientSecret: ${PLUGGY_CLIENT_SECRET:-}", api, StringComparison.Ordinal);
        Assert.Contains("Pluggy__AutoSync__Enabled: ${PLUGGY_AUTOSYNC_ENABLED:-false}", api, StringComparison.Ordinal);
        Assert.Contains("Pluggy__AutoSync__IntervalHours: ${PLUGGY_AUTOSYNC_INTERVAL_HOURS:-24}", api, StringComparison.Ordinal);
        // O exemplo versionado nunca carrega valores reais e mantém a sincronização automática desligada.
        Assert.Contains("PLUGGY_CLIENT_ID=\n", environment.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains("PLUGGY_CLIENT_SECRET=\n", environment.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains("PLUGGY_AUTOSYNC_ENABLED=false", environment, StringComparison.Ordinal);
        Assert.DoesNotContain("Pluggy__", compose[compose.IndexOf("  migrate:", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    [Fact]
    public void CutoverPlanIsOptionalForCleanInstallation_NotAnUnconditionalDeployGate()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "docker-compose.production.yml"));
        var deploy = File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "server", "deploy-saldo360"));
        Assert.DoesNotContain("FINANCIAL_WORKSPACE_CUTOVER_PLAN:?", compose, StringComparison.Ordinal);
        Assert.Contains("FINANCIAL_WORKSPACE_CUTOVER_PLAN: ${FINANCIAL_WORKSPACE_CUTOVER_PLAN:-}", compose, StringComparison.Ordinal);
        Assert.Contains("if [ -n \"$${FINANCIAL_WORKSPACE_CUTOVER_PLAN:-}\" ]; then", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("FINANCIAL_WORKSPACE_CUTOVER_PLAN ausente", deploy, StringComparison.Ordinal);
    }

    [Fact]
    public void CandidateNeverReceivesActiveApiAlias()
    {
        var script = File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "server", "deploy-saldo360"));

        Assert.DoesNotContain("--use-aliases", script, StringComparison.Ordinal);
        Assert.Contains("grep -Fxq api", script, StringComparison.Ordinal);
        Assert.Contains("alias produtivo api", script, StringComparison.Ordinal);
    }

    private static int Count(string value, string fragment) =>
        (value.Length - value.Replace(fragment, string.Empty, StringComparison.Ordinal).Length) / fragment.Length;

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Saldo360.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }
}
