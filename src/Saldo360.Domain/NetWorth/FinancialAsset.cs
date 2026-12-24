using Saldo360.Domain.Common;

namespace Saldo360.Domain.NetWorth;

public enum AssetType { RealEstate, Vehicle, Investment, Other }

public sealed record AssetDetails(string Name, AssetType Type, bool IsPaidOff);

/// <summary>
/// Bem informado pela pessoa (FINUX-66). O valor não fica aqui: cada avaliação é um <see cref="FinancialAssetValuation"/> com a própria data, e as anteriores são preservadas.
/// Saldo de conta não é bem cadastrado: entra sozinho no patrimônio, para não ser contado duas vezes.
/// </summary>
public sealed class FinancialAsset : Entity
{
    public const int NameMaxLength = 160;
    private FinancialAsset() { Name = string.Empty; }

    public Guid WorkspaceId { get; private init; }
    public string Name { get; private set; }
    public AssetType Type { get; private set; }
    /// <summary>A pessoa declarou que não há financiamento deste bem: sem isso, um imóvel ou veículo sem dívida cadastrada gera um aviso.</summary>
    public bool IsPaidOff { get; private set; }
    public DateTimeOffset CreatedAt { get; private init; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? ArchivedAt { get; private set; }

    public static FinancialAsset Create(Guid workspaceId, AssetDetails details, DateTimeOffset now) =>
        new() { WorkspaceId = workspaceId, Name = details.Name, Type = details.Type, IsPaidOff = details.IsPaidOff, CreatedAt = now, UpdatedAt = now };

    public void Update(AssetDetails details, DateTimeOffset now) { (Name, Type, IsPaidOff, UpdatedAt) = (details.Name, details.Type, details.IsPaidOff, now); }

    /// <summary>Vendido ou baixado: sai do patrimônio de agora em diante; as fotos dos meses anteriores não mudam.</summary>
    public void Archive(DateTimeOffset now) { if (ArchivedAt is null) ArchivedAt = UpdatedAt = now; }
}

/// <summary>Quanto o bem valia numa data, informado pela pessoa. Uma por data: informar a mesma data de novo corrige o valor.</summary>
public sealed class FinancialAssetValuation : Entity
{
    private FinancialAssetValuation() { }

    public Guid WorkspaceId { get; private init; }
    public Guid AssetId { get; private init; }
    public DateOnly ReferenceDate { get; private init; }
    public decimal Amount { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static FinancialAssetValuation Create(Guid workspaceId, Guid assetId, DateOnly date, decimal amount, DateTimeOffset now) =>
        new() { WorkspaceId = workspaceId, AssetId = assetId, ReferenceDate = date, Amount = amount, UpdatedAt = now };

    public void Correct(decimal amount, DateTimeOffset now) => (Amount, UpdatedAt) = (amount, now);
}

/// <summary>
/// Foto do patrimônio de um mês. É regravada enquanto o mês corre e fica como estava na virada: faturas e dívidas de meses passados não podem ser recalculadas com segurança.
/// <see cref="Lines"/> guarda cada linha com valor, data e origem (JSON), para o histórico continuar explicável.
/// </summary>
public sealed class FinancialNetWorthSnapshot : Entity
{
    private FinancialNetWorthSnapshot() { Lines = "[]"; Reasons = "[]"; }

    public Guid WorkspaceId { get; private init; }
    public DateOnly Competence { get; private init; }
    public DateOnly ReferenceDate { get; private set; }
    public decimal Assets { get; private set; }
    public decimal Liabilities { get; private set; }
    public string Lines { get; private set; }
    /// <summary>O que faltava para o total ser completo (JSON); vazio = completo.</summary>
    public string Reasons { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static FinancialNetWorthSnapshot Create(Guid workspaceId, DateOnly competence) =>
        competence.Day == 1 ? new() { WorkspaceId = workspaceId, Competence = competence } : throw new ArgumentException("A competência deve ser o primeiro dia do mês.", nameof(competence));

    public void Record(DateOnly referenceDate, decimal assets, decimal liabilities, string lines, string reasons, DateTimeOffset now)
    {
        if (referenceDate.Year != Competence.Year || referenceDate.Month != Competence.Month) throw new InvalidOperationException("A foto de um mês encerrado não muda.");
        (ReferenceDate, Assets, Liabilities, Lines, Reasons, UpdatedAt) = (referenceDate, assets, liabilities, lines, reasons, now);
    }
}
