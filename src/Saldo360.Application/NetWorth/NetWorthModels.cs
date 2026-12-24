using Saldo360.Domain.NetWorth;

namespace Saldo360.Application.NetWorth;

public static class NetWorthKind
{
    public const string Account = "Account", Overdraft = "Overdraft", Card = "Card", Debt = "Debt", Tax = "Tax";
}

/// <summary>De onde veio o valor: <c>Entries</c> (lançamentos da conta), <c>Invoices</c> (faturas e parcelas do cartão), <c>Informed</c> (digitado pela pessoa) ou <c>Reserve</c> (percentual sobre a receita já recebida).</summary>
public static class NetWorthOrigin
{
    public const string Entries = "Entries", Invoices = "Invoices", Informed = "Informed", Reserve = "Reserve";
}

/// <summary>O que falta para o total ser completo. Nunca é tratado como zero em silêncio.</summary>
public static class NetWorthReason
{
    public const string AccountWithoutBalance = "AccountWithoutBalance", AssetWithoutValuation = "AssetWithoutValuation", DebtWithoutBalance = "DebtWithoutBalance",
        FinancingWithoutDebt = "FinancingWithoutDebt", AssetWithoutDebt = "AssetWithoutDebt", CardIncomplete = "CardIncomplete";
}

/// <summary>Uma linha do patrimônio. <c>AssetId</c> só nos bens cadastrados: é por ele que a tela abre as avaliações.</summary>
public sealed record NetWorthLine(string Kind, string Name, decimal Amount, DateOnly? ReferenceDate, string Origin, string? Scope = null, bool IsOld = false, Guid? AssetId = null);

public sealed record NetWorthGap(string Reason, string? Name);

/// <summary>Patrimônio numa data. <c>HasBase</c> falso = nenhuma conta com saldo nem bem avaliado: não há patrimônio a mostrar, só dívidas soltas ou nada.</summary>
public sealed record NetWorthPosition(DateOnly ReferenceDate, IReadOnlyList<NetWorthLine> Assets, IReadOnlyList<NetWorthLine> Liabilities, IReadOnlyList<NetWorthGap> Gaps, bool HasBase)
{
    public decimal AssetTotal => Assets.Sum(line => line.Amount);
    public decimal LiabilityTotal => Liabilities.Sum(line => line.Amount);
    public string State => !HasBase ? "Unavailable" : Gaps.Count > 0 ? "Partial" : "Complete";
}

public sealed record AssetValuationFact(Guid Id, DateOnly ReferenceDate, decimal Amount);
public sealed record AssetFact(Guid Id, string Name, AssetType Type, bool IsPaidOff, IReadOnlyList<AssetValuationFact> Valuations);

public sealed record NetWorthLineDto(string Kind, string Name, string Amount, DateOnly? ReferenceDate, string Origin, string? Scope, bool IsOld, Guid? AssetId);
public sealed record NetWorthMonthDto(string Competence, DateOnly ReferenceDate, bool IsCurrent, string State, string Assets, string Liabilities, string Net,
    IReadOnlyList<NetWorthLineDto> AssetLines, IReadOnlyList<NetWorthLineDto> LiabilityLines, IReadOnlyList<NetWorthGap> Gaps);
public sealed record AssetValuationDto(Guid Id, DateOnly ReferenceDate, string Amount);
public sealed record AssetDto(Guid Id, string Name, string Type, bool IsPaidOff, IReadOnlyList<AssetValuationDto> Valuations);

/// <summary><c>Current</c> é calculado na leitura e nulo sem base; <c>History</c> são os meses encerrados, do mais novo ao mais antigo, como foram guardados.</summary>
public sealed record NetWorthDto(DateOnly AsOf, string State, NetWorthMonthDto? Current, IReadOnlyList<NetWorthMonthDto> History, IReadOnlyList<AssetDto> Assets);

public sealed record NetWorthSummaryDto(DateOnly AsOf, string State, string? Net);

public sealed record AssetInput(string? Name, string? Type, bool? IsPaidOff, string? Amount, DateOnly? ReferenceDate);
public sealed record ValuationInput(string? Amount, DateOnly? ReferenceDate);

public enum NetWorthAccess { Allowed, NotFound, Invalid, Conflict }
public sealed record NetWorthResult(NetWorthAccess Access, Guid? AssetId = null, IDictionary<string, string[]>? Errors = null, string? Message = null);

public interface INetWorthRepository
{
    /// <summary>Bens não arquivados com todas as avaliações, da mais nova à mais antiga.</summary>
    Task<IReadOnlyList<AssetFact>> ListAssetsAsync(Guid workspaceId, CancellationToken ct);
    Task<FinancialAsset?> FindAssetAsync(Guid workspaceId, Guid assetId, CancellationToken ct);
    Task<IReadOnlyList<FinancialAssetValuation>> FindValuationsAsync(Guid workspaceId, Guid assetId, CancellationToken ct);
    /// <summary>Entradas por categoria e mês nas contas pessoais (sem estornos nem canceladas), de <paramref name="from"/> até antes de <paramref name="until"/>, e os meses com algum lançamento nelas.</summary>
    Task<(IReadOnlyList<IncomeFact> Income, IReadOnlySet<DateOnly> HistoryMonths)> ReadPersonalIncomeAsync(Guid workspaceId, DateOnly from, DateOnly until, CancellationToken ct);
    void Add(FinancialAsset asset);
    void Add(FinancialAssetValuation valuation);
    void Remove(FinancialAssetValuation valuation);
    Task<IReadOnlyList<FinancialNetWorthSnapshot>> ListSnapshotsAsync(Guid workspaceId, DateOnly before, int limit, CancellationToken ct);
    Task<FinancialNetWorthSnapshot?> FindSnapshotAsync(Guid workspaceId, DateOnly competence, CancellationToken ct);
    void Add(FinancialNetWorthSnapshot snapshot);
    /// <summary>Falso se outra gravação criou o mesmo registro antes.</summary>
    Task<bool> SaveAsync(CancellationToken ct);
}
