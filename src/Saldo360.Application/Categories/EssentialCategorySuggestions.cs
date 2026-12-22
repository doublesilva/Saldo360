using Saldo360.Application.Budgets;
using Saldo360.Application.Classification;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Categories;

namespace Saldo360.Application.Categories;

/// <summary><c>MonthsWithExpenses</c> de <c>MonthsAnalyzed</c> meses fechados com despesa na categoria. <c>IncludesSubcategories</c>: marcar também torna essenciais as subcategorias.</summary>
public sealed record EssentialCategorySuggestion(Guid CategoryId, string Name, string? ParentName, int MonthsWithExpenses, int MonthsAnalyzed, bool IncludesSubcategories);

/// <summary>
/// Sugere categorias que costumam ser essenciais e são usadas com regularidade (FINUX-62). O tipo "Fixa" nunca é usado como evidência: uma assinatura é fixa e não é essencial,
/// o mercado é essencial e não é fixo. Só lê; quem marca é a pessoa.
/// </summary>
public sealed class EssentialCategorySuggestionService(IFinancialWorkspaceRepository workspaces, IFinancialCategoryRepository categories, IFinancialBudgetExecutionRepository facts)
{
    /// <summary>A mesma janela da cobertura de despesas essenciais.</summary>
    public const int MonthsAnalyzed = 3;
    public const int MinMonths = 2;

    /// <summary>Necessidades básicas do catálogo padrão, além dos nomes curtos mais comuns. Lazer, móveis, assinaturas e encargos ficam de fora de propósito.</summary>
    private static readonly HashSet<string> TypicalNames = new[]
    {
        "Alimentação", "Mercado e feira", "Mercado", "Supermercado", "Moradia", "Contas da casa", "Aluguel e financiamento", "Aluguel", "Condomínio", "Energia", "Água", "Gás",
        "Transporte", "Deslocamentos", "Saúde", "Saúde e bem-estar", "Atendimento e plano de saúde", "Plano de saúde", "Farmácia", "Farmácia e cuidados pessoais",
        "Educação", "Escola", "Escola e materiais", "Internet e telefonia",
    }.Select(FinancialCategoryMatching.Key).ToHashSet(StringComparer.Ordinal);

    public async Task<IReadOnlyList<EssentialCategorySuggestion>?> ListAsync(Guid workspaceId, Guid userId, DateOnly today, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return null;
        var all = await categories.ListAsync(workspaceId, includeInactive: false, ct);
        var candidates = all.Where(c => c is { Type: CategoryType.Expense, IsAvailable: true, IsEssential: false } && TypicalNames.Contains(FinancialCategoryMatching.Key(c.Name))).ToList();
        if (candidates.Count == 0) return [];

        var through = new DateOnly(today.Year, today.Month, 1);
        var (window, _) = await facts.ReadFactsAsync(workspaceId, through.AddMonths(-MonthsAnalyzed), through, ct);
        var months = window.Where(fact => fact is { Amount: > 0m, CategoryId: not null }).GroupBy(fact => fact.CategoryId!.Value)
            .ToDictionary(group => group.Key, group => group.Select(fact => fact.Date.Month).Distinct().Count());
        var parents = all.Where(c => c.ParentCategoryId is not null).Select(c => c.ParentCategoryId!.Value).ToHashSet();
        return candidates.Where(c => months.GetValueOrDefault(c.Id) >= MinMonths)
            .Select(c => new EssentialCategorySuggestion(c.Id, c.Name, c.ParentName, months[c.Id], MonthsAnalyzed, parents.Contains(c.Id)))
            .OrderByDescending(s => s.MonthsWithExpenses).ThenBy(s => s.ParentName ?? s.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
