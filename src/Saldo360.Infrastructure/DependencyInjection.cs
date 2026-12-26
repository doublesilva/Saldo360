using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Accounts;
using Saldo360.Application.Ai;
using Saldo360.Infrastructure.Ai;
using Saldo360.Application.Categories;
using Saldo360.Application.Transactions;
using Saldo360.Application.Transfers;
using Saldo360.Application.Families;
using Saldo360.Application.Planning;
using Saldo360.Application.Debts;
using Saldo360.Application.Goals;
using Saldo360.Infrastructure.Goals;
using Saldo360.Application.Users;
using Saldo360.Infrastructure.Accounts;
using Saldo360.Infrastructure.Categories;
using Saldo360.Infrastructure.Transactions;
using Saldo360.Infrastructure.Transfers;
using Saldo360.Infrastructure.Authentication;
using Saldo360.Infrastructure.Families;
using Saldo360.Infrastructure.Planning;
using Saldo360.Infrastructure.Debts;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Infrastructure.Users;
using Saldo360.Application.Calendar;
using Saldo360.Infrastructure.Calendar;
using Saldo360.Application.Budgets;
using Saldo360.Application.CreditCards;
using Saldo360.Infrastructure.Budgets;
using Saldo360.Infrastructure.CreditCards;
using Saldo360.Infrastructure.Recurrences;
using Saldo360.Application.Recurrences;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Saldo360.Infrastructure.Health;

namespace Saldo360.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Saldo360";
    public const string DatabaseHealthCheckName = "postgresql";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // A mensagem cita apenas a chave, nunca o valor.
            throw new InvalidOperationException(
                $"A connection string '{ConnectionStringName}' não foi configurada. " +
                $"Defina 'ConnectionStrings:{ConnectionStringName}' via user-secrets ou variável de ambiente " +
                $"'ConnectionStrings__{ConnectionStringName}'.");
        }

        services.AddDbContext<Saldo360DbContext>(options => Saldo360DbContext.Configure(options, connectionString));

        var readinessTimeout = configuration.GetValue<TimeSpan?>("HealthChecks:ReadinessTimeout")
            ?? TimeSpan.FromSeconds(3);
        if (readinessTimeout <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("HealthChecks:ReadinessTimeout deve ser maior que zero.");
        }

        services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
            .Add(new HealthCheckRegistration(
                DatabaseHealthCheckName,
                serviceProvider => ActivatorUtilities.CreateInstance<DatabaseReadinessHealthCheck>(serviceProvider),
                HealthStatus.Unhealthy,
                ["ready"],
                readinessTimeout));

        services.AddDataProtection()
            .SetApplicationName("Saldo360")
            .PersistKeysToDbContext<Saldo360DbContext>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ITicketStore, DatabaseTicketStore>();

        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IFamilyRepository, FamilyRepository>();
        services.AddScoped<Saldo360.Application.Workspaces.IFinancialWorkspaceRepository, Saldo360.Infrastructure.Workspaces.FinancialWorkspaceRepository>();
        services.AddScoped<Saldo360.Application.Workspaces.IFinancialWorkspaceResetService, Saldo360.Infrastructure.Workspaces.FinancialWorkspaceResetService>();
        services.AddScoped<IFamilyInvitationRepository, FamilyInvitationRepository>();
        services.AddScoped<RequestReadSharing>();
        services.AddScoped<Saldo360.Application.IRequestReadSharing>(sp => sp.GetRequiredService<RequestReadSharing>());
        services.AddScoped<Saldo360.Application.IConsistentReads, ConsistentReads>();
        services.AddScoped<AccountListSharing>();
        services.AddScoped<IAccountListSharing>(sp => sp.GetRequiredService<AccountListSharing>());
        services.AddScoped<IFinancialAccountRepository, FinancialAccountRepository>();
        services.AddScoped<IFinancialCategoryRepository, FinancialCategoryRepository>();
        services.AddScoped<IFinancialTransactionRepository, FinancialTransactionRepository>();
        services.AddScoped<IFinancialTransferRepository, FinancialTransferRepository>();
        services.AddScoped<IFinancialPlannedTransferRepository, FinancialPlannedTransferRepository>();
        services.AddScoped<IFinancialPlannedTransactionRepository, FinancialPlannedTransactionRepository>();
        services.AddScoped<IReferenceLookup>(sp => sp.GetRequiredService<IFinancialPlannedTransactionRepository>());
        services.AddScoped<IFinancialCalendarRepository, FinancialCalendarRepository>();
        services.AddScoped<Saldo360.Infrastructure.Calendar.CalendarSnapshotSharing>();
        services.AddScoped<ICalendarSnapshotSharing>(sp => sp.GetRequiredService<Saldo360.Infrastructure.Calendar.CalendarSnapshotSharing>());
        services.AddScoped<IFinancialCalendarBalanceRepository, FinancialCalendarBalanceRepository>();
        services.AddScoped<IFinancialBudgetRepository, FinancialBudgetRepository>();
        services.AddScoped<Saldo360.Application.Bootstrap.IFinancialBootstrapExtensions, Saldo360.Infrastructure.Bootstrap.FinancialBootstrapExtensions>();
        services.AddScoped<Saldo360.Application.Bootstrap.IBootstrapProvenanceRepository, Saldo360.Infrastructure.Bootstrap.BootstrapProvenanceRepository>();
        services.AddScoped<IFinancialBudgetExecutionRepository, FinancialBudgetExecutionRepository>();
        services.AddScoped<Saldo360.Application.Classification.IExpenseNatureBatchRepository, Saldo360.Infrastructure.Budgets.ExpenseNatureBatchRepository>();
        services.AddScoped<IBudgetLayerReader, Saldo360.Infrastructure.Budgets.BudgetLayerReader>();
        services.AddScoped<IBudgetRuleRepository, Saldo360.Infrastructure.Budgets.BudgetRuleRepository>();
        services.AddScoped<IFinancialCreditCardRepository, FinancialCreditCardRepository>();
        services.AddScoped<IFinancialCreditCardPurchaseRepository, FinancialCreditCardPurchaseRepository>();
        services.AddScoped<Saldo360.Infrastructure.CreditCards.CardFactsSharing>();
        services.AddScoped<Saldo360.Application.CreditCards.Projection.ICardFactsSharing>(sp => sp.GetRequiredService<Saldo360.Infrastructure.CreditCards.CardFactsSharing>());
        services.AddScoped<Saldo360.Application.CreditCards.Projection.ICardProjectionRepository, CardProjectionRepository>();
        services.AddScoped<Saldo360.Application.Accounts.Reconciliation.IAccountBalanceReconciliationRepository, Saldo360.Infrastructure.Accounts.AccountBalanceReconciliationRepository>();
        services.AddScoped<Saldo360.Application.Dashboard.PlanActual.IPlanActualRepository, Saldo360.Infrastructure.Dashboard.PlanActualRepository>();
        services.AddScoped<Saldo360.Application.Dashboard.IOverdraftRecoveryRepository, Saldo360.Infrastructure.Dashboard.OverdraftRecoveryRepository>();
        services.AddScoped<Saldo360.Application.MonthlyPlan.IOverdraftExitPlanRepository, Saldo360.Infrastructure.Dashboard.OverdraftExitPlanRepository>();
        services.AddScoped<Saldo360.Infrastructure.MonthlyPlan.MonthlyPlanRepository>();
        services.AddScoped<Saldo360.Infrastructure.MonthlyPlan.IncomeForecastSharing>();
        services.AddScoped<Saldo360.Application.MonthlyPlan.IIncomeForecastSharing>(sp => sp.GetRequiredService<Saldo360.Infrastructure.MonthlyPlan.IncomeForecastSharing>());
        services.AddScoped<Saldo360.Application.MonthlyPlan.IMonthlyPlanRepository>(sp => sp.GetRequiredService<Saldo360.Infrastructure.MonthlyPlan.MonthlyPlanRepository>());
        services.AddScoped<Saldo360.Application.MonthlyPlan.IPlanHistoryWriter>(sp => sp.GetRequiredService<Saldo360.Infrastructure.MonthlyPlan.MonthlyPlanRepository>());
        services.AddScoped<IFinancialCreditCardInvoicePaymentRepository, FinancialCreditCardInvoicePaymentRepository>();
        services.AddScoped<IFinancialCreditCardInvoiceAdjustmentRepository, FinancialCreditCardInvoiceAdjustmentRepository>();
        services.AddScoped<IFinancialRecurrenceRepository, FinancialRecurrenceRepository>();
        services.AddScoped<IFinancialRecurrenceMaterializationRepository, FinancialRecurrenceMaterializationRepository>();
        services.AddScoped<IFinancialPlanningScenarioRepository, FinancialPlanningScenarioRepository>();
        services.AddScoped<IFinancialDebtRepository, FinancialDebtRepository>();
        services.AddScoped<IFinancialDebtInstallmentRepository, FinancialDebtInstallmentRepository>();
        services.AddScoped<IFinancialGoalRepository, FinancialGoalRepository>();
        services.AddScoped<IFinancialGoalAllocationRepository, FinancialGoalAllocationRepository>();
        services.AddScoped<Saldo360.Application.NetWorth.INetWorthRepository, Saldo360.Infrastructure.NetWorth.NetWorthRepository>();
        services.AddSingleton(configuration.GetSection(Saldo360.Infrastructure.NetWorth.NetWorthSnapshotOptions.SectionName).Get<Saldo360.Infrastructure.NetWorth.NetWorthSnapshotOptions>() ?? new());
        services.AddHostedService<Saldo360.Infrastructure.NetWorth.NetWorthSnapshotHostedService>();
        // Agente de IA (único cliente OpenAI): serve à classificação de lançamentos. A seção é AiAgent (ver AiAgentOptions).
        var aiAgent = configuration.GetSection(AiAgentOptions.SectionName).Get<AiAgentOptions>() ?? new AiAgentOptions();
        services.AddSingleton(aiAgent);
        services.AddHttpClient(OpenAiCompletionProvider.ClientName, client =>
        {
            client.BaseAddress = new Uri(aiAgent.Endpoint);
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(aiAgent.TimeoutSeconds, 5, 180));
        }).RemoveAllLoggers();
        services.AddSingleton<IAiCompletionProvider, OpenAiCompletionProvider>();

        AddPluggyPoc(services, configuration);
        AddIntegrations(services, configuration);
        AddTelegramSummary(services, configuration);

        return services;
    }

    /// <summary>Credenciais de terceiros, cifradas no banco. Cada integração se registra como <c>IIntegrationProvider</c>.</summary>
    private static void AddIntegrations(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(configuration.GetSection(Saldo360.Application.Integrations.IntegrationOptions.SectionName).Get<Saldo360.Application.Integrations.IntegrationOptions>() ?? new());
        services.AddSingleton<Saldo360.Infrastructure.Integrations.IntegrationCipher>();
        services.AddSingleton<Saldo360.Application.Integrations.IIntegrationCredentials, Saldo360.Infrastructure.Integrations.IntegrationCredentials>();
        services.AddScoped<Saldo360.Application.Integrations.IIntegrationService, Saldo360.Infrastructure.Integrations.IntegrationService>();
    }

    /// <summary>Aviso pelo Telegram (FINUX-23), desligado por padrão. A credencial do bot faz parte do endereço da chamada: o cliente não pode ter registros de URL.</summary>
    private static void AddTelegramSummary(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(configuration.GetSection(Saldo360.Application.Notifications.TelegramOptions.SectionName).Get<Saldo360.Application.Notifications.TelegramOptions>() ?? new());
        services.AddHttpClient(Saldo360.Infrastructure.Notifications.TelegramBotClient.ClientName, client =>
                client.Timeout = TimeSpan.FromSeconds(Saldo360.Infrastructure.Notifications.TelegramBotClient.LongPollSeconds + 15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }).RemoveAllLoggers();
        services.AddSingleton<Saldo360.Application.Notifications.ITelegramBotClient, Saldo360.Infrastructure.Notifications.TelegramBotClient>();
        services.AddSingleton<Saldo360.Infrastructure.Notifications.TelegramConnection>();
        services.AddScoped<Saldo360.Application.Integrations.IIntegrationProvider, Saldo360.Infrastructure.Notifications.TelegramIntegration>();
        services.AddSingleton<Saldo360.Infrastructure.Notifications.TelegramSecrets>();
        services.AddSingleton<Saldo360.Infrastructure.Notifications.TelegramSummaryRunner>();
        services.AddSingleton<Saldo360.Infrastructure.Notifications.TelegramDeliverySignal>();
        services.AddSingleton<Saldo360.Infrastructure.Notifications.TelegramChatHandler>();
        services.AddScoped<Saldo360.Application.Notifications.ITelegramSummaryService, Saldo360.Infrastructure.Notifications.TelegramSummaryService>();
        services.AddScoped<Saldo360.Application.Notifications.TelegramValuesComposer>();
        services.AddHostedService<Saldo360.Infrastructure.Notifications.TelegramDeliveryHostedService>();
        services.AddHostedService<Saldo360.Infrastructure.Notifications.TelegramUpdatesHostedService>();
    }

    /// <summary>POC Pluggy (somente leitura). Credenciais só por user-secrets/variáveis de ambiente (<c>Pluggy__ClientSecret</c>).</summary>
    private static void AddPluggyPoc(IServiceCollection services, IConfiguration configuration)
    {
        var pluggy = configuration.GetSection(Saldo360.Application.Pluggy.PluggyOptions.SectionName).Get<Saldo360.Application.Pluggy.PluggyOptions>() ?? new();
        services.AddSingleton(pluggy);
        // Caminhos e respostas da Pluggy carregam identificadores bancários: sem logs padrão de URL.
        services.AddHttpClient(Saldo360.Infrastructure.Pluggy.PluggyApiKeyProvider.ClientName, client =>
        {
            client.BaseAddress = new Uri(pluggy.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(pluggy.TimeoutSeconds, 5, 120));
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }).RemoveAllLoggers();
        services.AddSingleton<Saldo360.Infrastructure.Pluggy.PluggyApiKeyProvider>();
        services.AddSingleton<Saldo360.Application.Pluggy.IPluggyClient, Saldo360.Infrastructure.Pluggy.PluggyClient>();
        services.AddScoped<Saldo360.Application.Pluggy.IPluggyItemLinkRepository, Saldo360.Infrastructure.Pluggy.PluggyItemLinkRepository>();
        services.AddScoped<Saldo360.Application.Pluggy.IPluggyImportRepository, Saldo360.Infrastructure.Pluggy.PluggyImportRepository>();
        // T09.6: sincronização automática (desligada por padrão). Mesmo padrão de execução periódica do coletor de e-mail; sem infraestrutura nova de jobs.
        services.AddSingleton(configuration.GetSection(Saldo360.Application.Pluggy.PluggyAutoSyncOptions.SectionName).Get<Saldo360.Application.Pluggy.PluggyAutoSyncOptions>() ?? new());
        services.AddScoped<Saldo360.Application.Pluggy.IPluggySyncStateRepository, Saldo360.Infrastructure.Pluggy.PluggySyncStateRepository>();
        services.AddScoped<Saldo360.Application.Pluggy.IPluggyAutomationRepository, Saldo360.Infrastructure.Pluggy.PluggyAutomationRepository>();
        services.AddHostedService<Saldo360.Infrastructure.Pluggy.PluggyAutoSyncHostedService>();
        services.AddSingleton(configuration.GetSection(Saldo360.Infrastructure.Dashboard.OverviewWarmupOptions.SectionName).Get<Saldo360.Infrastructure.Dashboard.OverviewWarmupOptions>() ?? new());
        services.AddHostedService<Saldo360.Infrastructure.Dashboard.OverviewWarmupHostedService>();
        services.AddScoped<Saldo360.Application.Pluggy.IPluggyFinancialRepository, Saldo360.Infrastructure.Pluggy.PluggyFinancialRepository>();
        services.AddSingleton(configuration.GetSection(AutomaticDebitSettlementOptions.SectionName).Get<AutomaticDebitSettlementOptions>() ?? new());
        services.AddScoped<Saldo360.Application.Pluggy.IPluggyPostingEngine, Saldo360.Infrastructure.Pluggy.PluggyPostingEngine>();
        services.AddScoped<Saldo360.Application.Pluggy.IPluggyCategorizationRepository, Saldo360.Infrastructure.Pluggy.PluggyCategorizationRepository>();
        // Classificação financeira: o fallback de IA usa o provider de IA registrado acima (mesma credencial e cliente HTTP); só é "disponível" com AiEnabled.
        var classification = configuration.GetSection(Saldo360.Application.Classification.FinancialClassificationOptions.SectionName).Get<Saldo360.Application.Classification.FinancialClassificationOptions>() ?? new();
        services.AddSingleton(classification);
        services.AddSingleton<Saldo360.Application.Classification.IFinancialClassificationModel, Saldo360.Application.Classification.OpenAiFinancialClassificationModel>();
    }
}
