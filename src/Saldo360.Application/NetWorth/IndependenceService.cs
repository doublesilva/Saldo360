using Saldo360.Application.Accounts;
using Saldo360.Application.Categories;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.NetWorth;

/// <summary>FINUX-66: quanto das despesas essenciais a renda que não depende do trabalho cobre e por quantos meses o dinheiro das contas pessoais as pagaria. Só leitura.</summary>
public sealed class IndependenceService(IFinancialWorkspaceRepository workspaces, INetWorthRepository repository, IFinancialCategoryRepository categories, IFinancialAccountRepository accountList,
    FinancialAccountService accounts, EssentialSpendingService essentials, TimeProvider time)
{
    public async Task<IndependenceDto?> GetAsync(Guid workspaceId, Guid userId, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return null;
        var today = BusinessCalendar.Today(time.GetUtcNow());
        var first = IndependenceCalculator.FirstMonth(today);
        // As inativas também contam: o que entrou nelas antes de sair de uso é histórico do período.
        var marked = (await categories.ListAsync(workspaceId, includeInactive: true, ct)).Where(c => c.IsIndependentIncome).ToDictionary(c => c.Id, c => c.Path);
        var (income, history) = marked.Count == 0 ? ([], new HashSet<DateOnly>())
            : await repository.ReadPersonalIncomeAsync(workspaceId, first, first.AddMonths(EssentialCoverageCalculator.WindowMonths), ct);
        var balances = new List<decimal?>();
        foreach (var account in (await accountList.ListAsync(workspaceId, false, ct)).Where(a => a.FinancialScope == FinancialScope.PF))
            balances.Add((await accounts.GetBalanceAsync(workspaceId, account.Id, userId, today, ct)).Balance?.Balance);
        return IndependenceCalculator.Calculate(new(await essentials.MonthlyBaseAsync(workspaceId, userId, today, ct), marked, income, history, balances), today);
    }
}
