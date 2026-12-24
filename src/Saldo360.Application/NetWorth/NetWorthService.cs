using System.Globalization;
using System.Text.Json;
using Saldo360.Application.Accounts;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Debts;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;
using Saldo360.Domain.NetWorth;

namespace Saldo360.Application.NetWorth;

/// <summary>FINUX-66: patrimônio líquido calculado na leitura, bens avaliados pela pessoa e a foto de cada mês.</summary>
public sealed class NetWorthService(
    IFinancialWorkspaceRepository workspaces, INetWorthRepository repository, FinancialAccountService accounts, IFinancialAccountRepository accountList, CardProjectionService cards,
    IFinancialDebtRepository debts, FinancialDebtService debtTracking, IMonthlyPlanRepository plans, IConsistentReads consistentReads, TimeProvider time)
{
    public const int HistoryMonths = 36;

    public async Task<NetWorthDto?> GetAsync(Guid workspaceId, Guid userId, CancellationToken ct)
    {
        if (!await IsOwnerAsync(workspaceId, userId, ct)) return null;
        var today = Today();
        var (position, assets) = await PositionAsync(workspaceId, userId, today, ct);
        var history = await repository.ListSnapshotsAsync(workspaceId, Month(today), HistoryMonths, ct);
        return new(today, position.State, position.HasBase ? ToDto(position) : null, history.Select(FromSnapshot).ToList(),
            assets.Select(a => new AssetDto(a.Id, a.Name, a.Type.ToString(), a.IsPaidOff, a.Valuations.Select(v => new AssetValuationDto(v.Id, v.ReferenceDate, Money.Format(v.Amount))).ToList())).ToList());
    }

    /// <summary>Só o total, para a Saúde financeira.</summary>
    public async Task<NetWorthSummaryDto?> SummaryAsync(Guid workspaceId, Guid userId, CancellationToken ct)
    {
        if (!await IsOwnerAsync(workspaceId, userId, ct)) return null;
        var today = Today();
        var (position, _) = await PositionAsync(workspaceId, userId, today, ct);
        return new(today, position.State, position.HasBase ? Money.Format(position.AssetTotal - position.LiabilityTotal) : null);
    }

    /// <summary>Guarda a foto do mês corrente (regrava a do próprio mês; as dos meses encerrados nunca mudam). Falso quando não há base para uma foto.</summary>
    public async Task<bool> CaptureAsync(Guid workspaceId, Guid ownerUserId, CancellationToken ct)
    {
        var today = Today();
        var (position, _) = await PositionAsync(workspaceId, ownerUserId, today, ct);
        if (!position.HasBase) return false;
        var snapshot = await repository.FindSnapshotAsync(workspaceId, Month(today), ct);
        if (snapshot is null) repository.Add(snapshot = FinancialNetWorthSnapshot.Create(workspaceId, Month(today)));
        var lines = new StoredLines(position.Assets, position.Liabilities);
        snapshot.Record(today, position.AssetTotal, position.LiabilityTotal, JsonSerializer.Serialize(lines), JsonSerializer.Serialize(position.Gaps), time.GetUtcNow());
        return await repository.SaveAsync(ct);
    }

    public async Task<NetWorthResult> CreateAssetAsync(Guid workspaceId, Guid userId, AssetInput input, CancellationToken ct)
    {
        if (!await IsOwnerAsync(workspaceId, userId, ct)) return new(NetWorthAccess.NotFound);
        var errors = new Dictionary<string, string[]>();
        var details = Details(input, errors);
        var (amount, date) = Valuation(new(input.Amount, input.ReferenceDate), errors);
        if (errors.Count > 0) return new(NetWorthAccess.Invalid, Errors: errors);
        var now = time.GetUtcNow();
        var asset = FinancialAsset.Create(workspaceId, details!, now);
        repository.Add(asset);
        repository.Add(FinancialAssetValuation.Create(workspaceId, asset.Id, date, amount, now));
        await repository.SaveAsync(ct);
        return new(NetWorthAccess.Allowed, asset.Id);
    }

    /// <summary>Corrige nome, tipo e quitação. O valor muda só por uma nova avaliação.</summary>
    public async Task<NetWorthResult> UpdateAssetAsync(Guid workspaceId, Guid userId, Guid assetId, AssetInput input, CancellationToken ct)
    {
        if (await FindAsync(workspaceId, userId, assetId, ct) is not { } asset) return new(NetWorthAccess.NotFound);
        var errors = new Dictionary<string, string[]>();
        if (Details(input, errors) is not { } details) return new(NetWorthAccess.Invalid, Errors: errors);
        asset.Update(details, time.GetUtcNow());
        await repository.SaveAsync(ct);
        return new(NetWorthAccess.Allowed, asset.Id);
    }

    public async Task<NetWorthResult> ArchiveAssetAsync(Guid workspaceId, Guid userId, Guid assetId, CancellationToken ct)
    {
        if (await FindAsync(workspaceId, userId, assetId, ct) is not { } asset) return new(NetWorthAccess.NotFound);
        asset.Archive(time.GetUtcNow());
        await repository.SaveAsync(ct);
        return new(NetWorthAccess.Allowed, asset.Id);
    }

    /// <summary>Nova avaliação; na mesma data de uma existente, corrige o valor dela.</summary>
    public async Task<NetWorthResult> ValueAssetAsync(Guid workspaceId, Guid userId, Guid assetId, ValuationInput input, CancellationToken ct)
    {
        if (await FindAsync(workspaceId, userId, assetId, ct) is not { } asset) return new(NetWorthAccess.NotFound);
        var errors = new Dictionary<string, string[]>();
        var (amount, date) = Valuation(input, errors);
        if (errors.Count > 0) return new(NetWorthAccess.Invalid, Errors: errors);
        var now = time.GetUtcNow();
        if ((await repository.FindValuationsAsync(workspaceId, assetId, ct)).SingleOrDefault(v => v.ReferenceDate == date) is { } same) same.Correct(amount, now);
        else repository.Add(FinancialAssetValuation.Create(workspaceId, assetId, date, amount, now));
        return await repository.SaveAsync(ct) ? new(NetWorthAccess.Allowed, asset.Id) : new(NetWorthAccess.Conflict, Message: "Outra avaliação desta data acabou de ser salva. Atualize e confira.");
    }

    public async Task<NetWorthResult> RemoveValuationAsync(Guid workspaceId, Guid userId, Guid assetId, Guid valuationId, CancellationToken ct)
    {
        if (await FindAsync(workspaceId, userId, assetId, ct) is null) return new(NetWorthAccess.NotFound);
        var all = await repository.FindValuationsAsync(workspaceId, assetId, ct);
        if (all.SingleOrDefault(v => v.Id == valuationId) is not { } valuation) return new(NetWorthAccess.NotFound);
        if (all.Count == 1) return new(NetWorthAccess.Conflict, Message: "Esta é a única avaliação do bem. Informe outra antes de apagar, ou remova o bem.");
        repository.Remove(valuation);
        await repository.SaveAsync(ct);
        return new(NetWorthAccess.Allowed, assetId);
    }

    /// <summary>Tudo de um único instante do banco: um pagamento gravado no meio não aparece no saldo e na fatura ao mesmo tempo.</summary>
    private Task<(NetWorthPosition Position, IReadOnlyList<AssetFact> Assets)> PositionAsync(Guid workspaceId, Guid userId, DateOnly today, CancellationToken ct) => consistentReads.RunAsync(async () =>
    {
        var positions = new List<AccountPosition>();
        foreach (var account in await accountList.ListAsync(workspaceId, false, ct))
            positions.Add(new(account.Name, account.FinancialScope.ToString(), (await accounts.GetBalanceAsync(workspaceId, account.Id, userId, today, ct)).Balance?.Balance));
        var assets = await repository.ListAssetsAsync(workspaceId, ct);
        var month = Month(today);
        var forecast = positions.Any(p => p.Scope == nameof(FinancialScope.PJ)) ? await plans.LoadIncomeForecastAsync(workspaceId, month, month.AddMonths(2).AddDays(-1), today, ct) : IncomeForecastView.None;
        var facts = new NetWorthFacts(positions, assets, await cards.ComputeAsync(workspaceId, today, null, ct), await debts.ListAsync(workspaceId, false, ct),
            (await debtTracking.SuggestTrackingAsync(workspaceId, userId, ct))?.Count ?? 0, NetWorthCalculator.TaxOwed(forecast, today));
        return (NetWorthCalculator.Calculate(facts, today), assets);
    }, ct);

    private sealed record StoredLines(IReadOnlyList<NetWorthLine> Assets, IReadOnlyList<NetWorthLine> Liabilities);

    private static NetWorthMonthDto ToDto(NetWorthPosition p, bool current = true) => new(p.ReferenceDate.ToString("yyyy-MM", CultureInfo.InvariantCulture), p.ReferenceDate, current, p.State,
        Money.Format(p.AssetTotal), Money.Format(p.LiabilityTotal), Money.Format(p.AssetTotal - p.LiabilityTotal), p.Assets.Select(Line).ToList(), p.Liabilities.Select(Line).ToList(), p.Gaps);

    private static NetWorthMonthDto FromSnapshot(FinancialNetWorthSnapshot snapshot)
    {
        var lines = JsonSerializer.Deserialize<StoredLines>(snapshot.Lines)!;
        return ToDto(new(snapshot.ReferenceDate, lines.Assets, lines.Liabilities, JsonSerializer.Deserialize<List<NetWorthGap>>(snapshot.Reasons)!, true), false);
    }

    private static NetWorthLineDto Line(NetWorthLine l) => new(l.Kind, l.Name, Money.Format(l.Amount), l.ReferenceDate, l.Origin, l.Scope, l.IsOld, l.AssetId);

    private static AssetDetails? Details(AssetInput input, Dictionary<string, string[]> errors)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) errors["name"] = ["Informe o nome do bem."];
        else if (name.Length > FinancialAsset.NameMaxLength) errors["name"] = [$"O nome deve ter no máximo {FinancialAsset.NameMaxLength} caracteres."];
        if (!Enum.TryParse<AssetType>(input.Type, out var type) || !Enum.GetNames<AssetType>().Contains(input.Type)) errors["type"] = ["Escolha o tipo do bem."];
        return errors.Count > 0 ? null : new(name, type, input.IsPaidOff ?? false);
    }

    private (decimal Amount, DateOnly Date) Valuation(ValuationInput input, Dictionary<string, string[]> errors)
    {
        if (!decimal.TryParse(input.Amount, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount)) errors["amount"] = ["Informe o valor do bem."];
        else if (amount < 0m) errors["amount"] = ["O valor não pode ser negativo. O que falta pagar do bem fica em Dívidas."];
        else if (Money.Validate(amount, "O valor") is { } invalid) errors["amount"] = [invalid];
        if (input.ReferenceDate is not { } date) errors["referenceDate"] = ["Informe a data da avaliação."];
        else if (date > Today()) errors["referenceDate"] = ["A data da avaliação não pode ser futura."];
        return (amount, input.ReferenceDate ?? default);
    }

    private async Task<FinancialAsset?> FindAsync(Guid workspaceId, Guid userId, Guid assetId, CancellationToken ct) =>
        await IsOwnerAsync(workspaceId, userId, ct) && await repository.FindAssetAsync(workspaceId, assetId, ct) is { ArchivedAt: null } asset ? asset : null;

    private async Task<bool> IsOwnerAsync(Guid workspaceId, Guid userId, CancellationToken ct) => await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is not null;
    private DateOnly Today() => BusinessCalendar.Today(time.GetUtcNow());
    private static DateOnly Month(DateOnly date) => new(date.Year, date.Month, 1);
}
