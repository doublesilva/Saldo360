using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Accounts.Reconciliation;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Accounts;

/// <summary>
/// Fatos das contas bancárias integradas para a reconciliação de saldo (T09.5): observações de saldo (âncoras, vigente e anteriores), movimentações
/// POSTED importadas com o estado de cada uma no Saldo360 e as pendentes. Somente leitura e restrito ao orçamento.
/// </summary>
internal sealed class AccountBalanceReconciliationRepository(Saldo360DbContext db) : IAccountBalanceReconciliationRepository
{
    private static readonly DateOnly UnplaceableDate = new(9999, 12, 30);

    public Task<IReadOnlyList<IntegratedAccountFacts>> LoadAsync(Guid workspaceId, Guid? accountId, CancellationToken ct) =>
        RequestReadSharing.ReadAsync(db, (nameof(AccountBalanceReconciliationRepository), workspaceId, accountId), () => ReadAsync(workspaceId, accountId, ct), ct);

    private async Task<IReadOnlyList<IntegratedAccountFacts>> ReadAsync(Guid workspaceId, Guid? accountId, CancellationToken ct)
    {
        var links = await (from link in db.PluggyAccountLinks.AsNoTracking()
                           join account in db.FinancialAccounts.AsNoTracking() on link.FinancialAccountId equals account.Id
                           where link.WorkspaceId == workspaceId && account.WorkspaceId == workspaceId && link.Kind == PluggyLinkedAccountKind.Bank
                              && (accountId == null || account.Id == accountId)
                           orderby account.Name
                           select new { Link = link, Account = account }).ToListAsync(ct);
        if (links.Count == 0) return [];
        var accountIds = links.Select(x => x.Account.Id).ToList();
        var linkIds = links.Select(x => x.Link.Id).ToList();
        var connectionIds = links.Select(x => x.Link.ConnectionId).Distinct().ToList();

        var anchors = (await db.FinancialAccountBalanceAnchors.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && accountIds.Contains(a.AccountId)).OrderBy(a => a.ObservedAt).ToListAsync(ct))
            .GroupBy(a => a.AccountId).ToDictionary(g => g.Key, g => g.ToList());
        // A mesma conexão traz também os cartões, que são a maior parte dos importados: só as contas bancárias vinculadas, e só as colunas usadas.
        var externalAccountIds = links.Select(x => x.Link.PluggyAccountId).Distinct().ToList();
        var transactions = await db.PluggyImportedTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && connectionIds.Contains(t.ConnectionId) && externalAccountIds.Contains(t.PluggyAccountId) && (t.Status == PluggyTransactionStatus.Posted || t.Status == PluggyTransactionStatus.Pending))
            .Select(t => new { t.Id, t.ConnectionId, t.PluggyAccountId, t.Status, t.Date, t.Amount, t.Currency, t.Type, t.Description, t.MissingSyncCount }).ToListAsync(ct);
        var postings = (await db.PluggyPostings.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && linkIds.Contains(p.AccountLinkId))
            .Select(p => new { p.ImportedTransactionId, p.State, p.Reason }).ToListAsync(ct)).ToDictionary(p => p.ImportedTransactionId);

        var replaced = await ReplacedIgnoredMovementReader.LoadAsync(db, workspaceId, ct);

        var result = new List<IntegratedAccountFacts>();
        foreach (var item in links)
        {
            var link = item.Link;
            var mine = transactions.Where(t => t.ConnectionId == link.ConnectionId && t.PluggyAccountId == link.PluggyAccountId).ToList();
            var posted = mine.Where(t => t.Status == PluggyTransactionStatus.Posted).Select(t =>
            {
                postings.TryGetValue(t.Id, out var posting);
                return new BankMovementFact(t.Date is { } date ? PluggyFinancialMapperDate(date) : UnplaceableDate, ReplacedIgnoredMovementReader.SignedAmount(t.Amount, t.Currency, t.Type),
                    posting?.State.ToString() ?? "Unprocessed", posting?.Reason, replaced.Contains(t.Id));
            }).ToList();
            var pending = mine.Where(t => t.Status == PluggyTransactionStatus.Pending && t.MissingSyncCount == 0)
                .Select(t => new PendingMovementFact(t.Date is { } date ? PluggyFinancialMapperDate(date) : UnplaceableDate, ReplacedIgnoredMovementReader.SignedAmount(t.Amount, t.Currency, t.Type), string.IsNullOrWhiteSpace(t.Description) ? "Débito pendente" : t.Description.Trim())).ToList();
            var anchorFacts = anchors.GetValueOrDefault(item.Account.Id, []).Select(a => new AnchorFact(a.ObservedAt, a.AsOfDate, a.Amount, a.Kind.ToString(), a.Source, a.Reliability.ToString(),
                a.UnavailableReason, a.IsCurrent, a.DerivedOpeningAmount, a.DerivedOpeningDate)).ToList();
            result.Add(new(item.Account.Id, item.Account.Name, item.Account.Scope.ToString(), item.Account.IsActive, link.Status.ToString(), link.LastSyncedAt, link.ImportFrom,
                link.OverdraftContractedLimit, link.OverdraftUsedLimit, link.PluggySubtype, anchorFacts, posted, pending));
        }
        return result;
    }

    // Mesma data de negócio que o motor de lançamentos usa para a movimentação.
    private static DateOnly PluggyFinancialMapperDate(DateTimeOffset date) => Saldo360.Application.Pluggy.PluggyFinancialMapper.BusinessDate(date);
}
