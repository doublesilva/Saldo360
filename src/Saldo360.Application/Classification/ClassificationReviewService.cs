using Saldo360.Application.Budgets;
using Saldo360.Application.Pluggy;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;
using Saldo360.Domain.Pluggy;
using System.Globalization;

namespace Saldo360.Application.Classification;

/// <summary>Onde a classificação deste registro é corrigida: lançamento, compra de cartão (inclusive a importada), previsão, ou em lugar nenhum (encargo de fatura, dívida).</summary>
public enum ClassificationAction { Transaction, CardPurchase, Planned, None }

/// <summary>
/// Um registro de despesa para revisar a classificação. <c>Scope</c> diz o alcance da correção: sempre o próprio registro (uma compra importada do banco é uma
/// cobrança, com uma parcela), nunca uma alteração em massa. <c>CanChangeCategory</c>: a categoria só se corrige aqui em registro importado da Pluggy (os demais
/// têm o seu formulário).
/// </summary>
public sealed record ClassificationReviewItem(ClassificationAction Action, Guid RecordId, Guid? CardId, DateOnly Date, string Description, decimal Amount, Guid? CategoryId, string? CategoryPath,
    ExpenseNature Nature, string? CardName, string? AccountName, bool Imported, bool CanChangeCategory, bool CanChangeNature, string Scope, Guid? SuggestedCategoryId = null);

public sealed record ClassificationReviewSample(DateOnly Date, string Description, string Amount);
/// <summary>Movimento de um grupo em que o usuário escolhe o que entra no lote. <c>BankHint</c>: categoria que o banco informou e o orçamento não tem.</summary>
public sealed record ClassificationReviewGroupItem(Guid PostingId, DateOnly Date, string Description, string Amount, string? BankHint);
/// <summary>Categoria aprendida. <c>Taught</c>: ensinada pelo usuário; senão, veio de <c>Matching</c> escolhas iguais em <c>Total</c>.</summary>
public sealed record LearnedMerchantRule(Guid PostingId, string MerchantName, string Description, string? AccountLabel, Guid CategoryId, bool Taught, int Matching, int Total);

/// <summary>Grupo da fila. <c>Items</c> só vem no grupo por loja de marketplace, que vende de tudo: ali o lote pode levar parte dos movimentos e nunca ensina a categoria.</summary>
public sealed record ClassificationReviewGroup(Guid AccountLinkId, string? AccountLabel, string Description, string? Reason, bool IsIncome, int Count, string Amount,
    IReadOnlyList<Guid>? PostingIds = null, bool CanLearnMerchant = false, IReadOnlyList<ClassificationReviewSample>? Samples = null,
    Guid? SuggestedCategoryId = null, IReadOnlyList<ClassificationReviewGroupItem>? Items = null);

public sealed record NatureSuggestionRecord(Guid RecordId, DateOnly Date, string Description, string Amount);
/// <summary>Sugestão de tipo exibida com a evidência. Nada é gravado sem a confirmação, que vale exatamente para <c>Records</c>.</summary>
public sealed record NatureSuggestionGroup(string Description, string? AccountName, string? CardName, ExpenseNature Nature, NatureSuggestionBasis Basis, int Occurrences, int Months,
    string MinAmount, string MaxAmount, string Amount, IReadOnlyList<NatureSuggestionRecord> Records);

public sealed record ClassificationReviewPage(string Kind, DateOnly? From, DateOnly? To, bool WholeBudget, IReadOnlyList<ClassificationReviewItem> Items, int Total, int Page, int PageSize, int UnclassifiableCount,
    IReadOnlyList<ClassificationReviewGroup>? Groups = null, IReadOnlyList<LearnedMerchantRule>? LearnedMerchantRules = null, IReadOnlyList<NatureSuggestionGroup>? NatureSuggestions = null);

public enum ClassificationReviewAccess { Allowed, NotFound, Invalid }

public sealed record ClassificationReviewResult(ClassificationReviewAccess Access, ClassificationReviewPage? Page, IDictionary<string, string[]>? Errors = null)
{
    public static ClassificationReviewResult Invalid(string field, string message) => new(ClassificationReviewAccess.Invalid, null, new Dictionary<string, string[]> { [field] = [message] });
}

/// <summary>
/// Lista de revisão da classificação (R04). Mostra exatamente os registros que originam as contagens de "sem tipo de despesa" (mesma lista do orçamento, inclusive
/// compras de cartão) e de "sem categoria segura" (lançamentos e compras importados pela Pluggy). É edição de classificação: nada aqui concilia nem confere documentos.
/// </summary>
public sealed class ClassificationReviewService(IFinancialWorkspaceRepository workspaces, IFinancialBudgetExecutionRepository facts, IPluggyCategorizationRepository categorization, IExpenseNatureBatchRepository natures)
{
    public const string NatureKind = "nature";
    public const string CategoryKind = "category";
    public const int MaxPageSize = 100;
    public const int MaxBatchSize = 100;
    public const int MaxGroups = 40;

    public async Task<ClassificationReviewResult> ListAsync(Guid workspaceId, Guid userId, string? kind, DateOnly? from, DateOnly? to, int page, int pageSize, DateOnly today, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return new(ClassificationReviewAccess.NotFound, null);
        kind ??= NatureKind;
        if (kind is not (NatureKind or CategoryKind)) return ClassificationReviewResult.Invalid("kind", "Use nature ou category.");
        if (from is { } f && to is { } t && f > t) return ClassificationReviewResult.Invalid("from", "O início do período não pode ser posterior ao fim.");
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        return kind == NatureKind ? await NatureAsync(workspaceId, from, to, page, pageSize, today, ct) : await CategoryAsync(workspaceId, page, pageSize, ct);
    }

    private async Task<ClassificationReviewResult> NatureAsync(Guid workspaceId, DateOnly? from, DateOnly? to, int page, int pageSize, DateOnly today, CancellationToken ct)
    {
        // Sem período: o mês corrente (o mesmo recorte do orçamento do mês).
        var (start, end) = NaturePeriod(from, to, today);
        var (window, paths) = await facts.ReadFactsAsync(workspaceId, NatureWindowStart(start, end), end.AddDays(1), ct);
        var undefined = window.Where(fact => fact.Date >= start && fact.Nature == ExpenseNature.Undefined && fact.Amount > 0m).ToList();
        var classifiable = undefined.Where(fact => fact.IsClassifiable).OrderBy(fact => fact.Date).ThenBy(fact => fact.Description, StringComparer.CurrentCultureIgnoreCase).ThenBy(fact => fact.RecordId).ToList();
        var items = classifiable.Skip((page - 1) * pageSize).Take(pageSize).Select(fact => ToItem(fact, paths)).ToList();
        return new(ClassificationReviewAccess.Allowed, new(NatureKind, start, end, false, items, classifiable.Count, page, pageSize, undefined.Count - classifiable.Count,
            NatureSuggestions: page == 1 ? ExpenseNatureSuggester.Suggest(window, start, end).Take(MaxGroups).Select(ToGroup).ToList() : null));
    }

    private static (DateOnly Start, DateOnly End) NaturePeriod(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var start = from ?? new DateOnly(today.Year, today.Month, 1);
        return (start, to ?? start.AddMonths(1).AddDays(-1));
    }

    /// <summary>A evidência precisa de meses anteriores ao período em revisão.</summary>
    private static DateOnly NatureWindowStart(DateOnly start, DateOnly end)
    {
        var history = new DateOnly(end.Year, end.Month, 1).AddMonths(1 - ExpenseNatureSuggester.HistoryMonths);
        return history < start ? history : start;
    }

    private static NatureSuggestionGroup ToGroup(NatureSuggestion suggestion)
    {
        var records = RecordsOf(suggestion);
        var latest = records[0];
        return new(latest.Description, latest.AccountName, latest.CardName, suggestion.Nature, suggestion.Basis, suggestion.Occurrences, suggestion.Months,
            Money.Format(suggestion.MinAmount), Money.Format(suggestion.MaxAmount), Money.Format(records.Sum(fact => fact.Amount)),
            records.Select(fact => new NatureSuggestionRecord(EditableIdOf(fact), fact.Date, fact.Description, Money.Format(fact.Amount))).ToList());
    }

    /// <summary>Os registros a que a confirmação se aplica, do mais recente ao mais antigo.</summary>
    private static List<BudgetFact> RecordsOf(NatureSuggestion suggestion) => suggestion.Pending.OrderByDescending(fact => fact.Date).ThenBy(fact => fact.RecordId).Take(MaxBatchSize).ToList();

    /// <summary>No cartão, o tipo fica na compra.</summary>
    private static Guid EditableIdOf(BudgetFact fact) => fact.PurchaseId ?? fact.RecordId;

    /// <summary>
    /// Confirma uma sugestão de tipo. A sugestão é recalculada para o mesmo período: se os registros, o tipo sugerido ou a evidência mudaram desde a leitura, nada é gravado.
    /// </summary>
    public async Task<PluggyResult<int>> ConfirmNatureSuggestionAsync(Guid workspaceId, Guid userId, IReadOnlyList<Guid>? recordIds, ExpenseNature nature, DateOnly from, DateOnly to,
        DateTimeOffset now, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return PluggyResult<int>.NotFound();
        if (recordIds is not { Count: >= 1 and <= MaxBatchSize } || nature == ExpenseNature.Undefined || from > to)
            return PluggyResult<int>.Invalid("Revise os dados exibidos antes de confirmar a sugestão.");
        var (window, _) = await facts.ReadFactsAsync(workspaceId, NatureWindowStart(from, to), to.AddDays(1), ct);
        var requested = recordIds.ToHashSet();
        var records = ExpenseNatureSuggester.Suggest(window, from, to).Where(suggestion => suggestion.Nature == nature).Select(RecordsOf)
            .FirstOrDefault(items => requested.SetEquals(items.Select(EditableIdOf)));
        if (records is null || !await natures.ApplyAsync(workspaceId, userId, records.Where(fact => !fact.IsCard).Select(EditableIdOf).ToHashSet(),
                records.Where(fact => fact.IsCard).Select(EditableIdOf).ToHashSet(), nature, now, ct))
            return new(PluggyAccess.Conflict, Message: "Estas despesas mudaram desde a leitura e nada foi gravado.");
        return PluggyResult<int>.Ok(requested.Count);
    }

    private static ClassificationReviewItem ToItem(BudgetFact fact, IReadOnlyDictionary<Guid, string> paths)
    {
        var path = fact.CategoryId is { } id && paths.TryGetValue(id, out var p) ? p : null;
        return fact.Origin switch
        {
            BudgetFactOrigin.CardInstallment => new(ClassificationAction.CardPurchase, fact.PurchaseId ?? fact.RecordId, fact.CardId, fact.Date, fact.Description, fact.Amount, fact.CategoryId, path, fact.Nature,
                fact.CardName, null, fact.Imported, fact.Imported, true, "Esta compra (as parcelas herdam o tipo)"),
            BudgetFactOrigin.PlannedTransaction => new(ClassificationAction.Planned, fact.RecordId, null, fact.Date, fact.Description, fact.Amount, fact.CategoryId, path, fact.Nature,
                null, fact.AccountName, false, false, false, "Esta previsão (editada em Previsões)"),
            _ => new(ClassificationAction.Transaction, fact.RecordId, null, fact.Date, fact.Description, fact.Amount, fact.CategoryId, path, fact.Nature,
                null, fact.AccountName, fact.Imported, fact.Imported, true, "Este lançamento"),
        };
    }

    /// <summary>Lançamentos e compras importados pela Pluggy que ficaram sem categoria segura (orçamento inteiro, não só um mês).</summary>
    private async Task<ClassificationReviewResult> CategoryAsync(Guid workspaceId, int page, int pageSize, CancellationToken ct)
    {
        var candidates = await categorization.ListCandidatesAsync(workspaceId, ct);
        var pending = candidates.Where(IsPendingCategory)
            .OrderBy(c => c.Date).ThenBy(c => c.Description, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.PostingId).ToList();
        var available = (await categorization.ListCategoriesAsync(workspaceId, ct)).Where(c => c.IsAvailable && c.Type == CategoryType.Expense).Select(c => c.Id).ToHashSet();
        var suggestions = CategoryLearning.Suggestions(candidates).Where(s => available.Contains(s.Value)).ToDictionary(s => s.Key, s => s.Value);
        var items = pending.Skip((page - 1) * pageSize).Take(pageSize).Select(c => c.IsCardPurchase
            ? new ClassificationReviewItem(ClassificationAction.CardPurchase, c.RecordId ?? c.PostingId, c.CardId, c.Date, c.Description, c.Amount, c.CurrentCategoryId, null, c.Nature, null, null, true, true, true, "Esta compra (uma cobrança do banco)", SuggestionFor(c, suggestions))
            : new ClassificationReviewItem(ClassificationAction.Transaction, c.RecordId ?? c.PostingId, null, c.Date, c.Description, c.Amount, c.CurrentCategoryId, null, c.Nature, null, null, true, true, true, "Este lançamento", SuggestionFor(c, suggestions))).ToList();
        return new(ClassificationReviewAccess.Allowed, new(CategoryKind, null, null, true, items, pending.Count, page, pageSize, 0,
            page == 1 ? GroupCategoryReview(pending, suggestions) : null,
            page == 1 ? ListLearnedMerchantRules(candidates) : null));
    }

    private static IReadOnlyList<LearnedMerchantRule> ListLearnedMerchantRules(IReadOnlyList<PluggyCategorizationCandidate> candidates) =>
        CategoryLearning.Rules(candidates)
            .Select(r => new LearnedMerchantRule(r.Sample.PostingId, r.Key.Merchant.Length > 0 ? r.Sample.MerchantName! : r.Sample.Description, r.Sample.Description, r.Sample.AccountLabel,
                r.CategoryId, r.Taught, r.Matching, r.Total))
            .OrderBy(r => r.AccountLabel, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.MerchantName, StringComparer.OrdinalIgnoreCase).ToList();

    private static Guid? SuggestionFor(PluggyCategorizationCandidate candidate, IReadOnlyDictionary<CategoryLearningKey, Guid>? suggestions) =>
        suggestions is not null && CategoryLearning.KeyOf(candidate) is { } key && suggestions.TryGetValue(key, out var category) ? category : null;

    public async Task<PluggyResult<int>> EditMerchantLearningAsync(Guid workspaceId, Guid userId, Guid postingId, Guid categoryId, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return PluggyResult<int>.NotFound();
        var updated = await categorization.EditMerchantLearningAsync(workspaceId, postingId, categoryId, ct);
        return updated == 0
            ? new(PluggyAccess.Conflict, Message: "A regra ou a categoria deixou de estar disponível. Atualize a lista e tente novamente.")
            : PluggyResult<int>.Ok(updated);
    }

    public async Task<PluggyResult<int>> RevokeMerchantLearningAsync(Guid workspaceId, Guid userId, Guid postingId, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return PluggyResult<int>.NotFound();
        return PluggyResult<int>.Ok(await categorization.RevokeMerchantLearningAsync(workspaceId, postingId, ct));
    }

    private static bool IsPendingCategory(PluggyCategorizationCandidate candidate) =>
        !candidate.IsManual && candidate.NeedsReview && candidate.PostingCategoryId is null;

    public async Task<PluggyResult<PluggyCategorizationApplied>> ApplyCategoryBatchAsync(Guid workspaceId, Guid userId, IReadOnlyList<Guid>? postingIds,
        Guid categoryId, string? previewAmount, DateTimeOffset now, CancellationToken ct, bool learnMerchant = false)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null)
            return PluggyResult<PluggyCategorizationApplied>.NotFound();
        if (postingIds is not { Count: >= 1 and <= MaxBatchSize } || postingIds.Distinct().Count() != postingIds.Count || categoryId == Guid.Empty
            || !decimal.TryParse(previewAmount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var expectedAmount))
            return PluggyResult<PluggyCategorizationApplied>.Invalid("Revise os dados exibidos antes de confirmar o lote.");

        var pending = (await categorization.ListCandidatesAsync(workspaceId, ct)).Where(IsPendingCategory).ToList();
        var requested = postingIds.ToHashSet();
        // Só o grupo por loja aceita parte dos movimentos; nos demais o lote é exatamente o grupo exibido.
        var group = GroupCategoryReview(pending).SingleOrDefault(g => g.PostingIds is { } ids && (g.Items is null ? requested.SetEquals(ids) : requested.IsSubsetOf(ids)));
        if (group is null || pending.Where(c => requested.Contains(c.PostingId)).Sum(c => c.Amount) != expectedAmount)
            return new(PluggyAccess.Conflict, Message: "O grupo mudou desde a prévia. Atualize a lista e revise novamente.");
        if (learnMerchant && !group.CanLearnMerchant)
            return PluggyResult<PluggyCategorizationApplied>.Invalid("O grupo precisa ser de uma única loja ou conta para aprender a categoria.");

        var type = group.IsIncome ? CategoryType.Income : CategoryType.Expense;
        var categories = await categorization.ListCategoriesAsync(workspaceId, ct);
        if (!categories.Any(c => c.Id == categoryId && c.IsAvailable && c.Type == type))
            return PluggyResult<PluggyCategorizationApplied>.Invalid("Escolha uma categoria ativa do mesmo tipo dos movimentos.");

        var decisions = pending.Where(c => requested.Contains(c.PostingId)).Select(c =>
            new PluggyCategoryDecision(c.PostingId, categoryId, null, null, PluggyCategorySource.User,
                learnMerchant ? PluggyPosting.MerchantLearningMethod : "manual:review-batch", "Categoria escolhida em lote pelo usuário", false, c.CurrentCategoryId)).ToList();
        return PluggyResult<PluggyCategorizationApplied>.Ok(await categorization.ApplyAsync(workspaceId, userId, decisions, now, ct));
    }

    /// <summary>
    /// Grupos equivalentes da fila. Os que podem ensinar vêm primeiro: uma decisão neles vale também para os próximos movimentos. Depois, as compras de marketplace reunidas por loja,
    /// qualquer que seja a descrição ou a indicação do banco.
    /// </summary>
    public static IReadOnlyList<ClassificationReviewGroup> GroupCategoryReview(IEnumerable<PluggyCategorizationCandidate> pending, IReadOnlyDictionary<CategoryLearningKey, Guid>? suggestions = null) =>
        pending.Where(item => item.AccountLinkId != Guid.Empty).Select(item => (Item: item, Key: CategoryLearning.KeyOf(item)))
            .GroupBy(x => StoreOf(x.Item, x.Key) is { } store
                ? (x.Item.AccountLinkId, x.Item.Kind, x.Item.IsIncome, Reason: null, Description: store, Operation: string.Empty, MerchantCategoryCode: null, Store: true)
                : (x.Item.AccountLinkId, x.Item.Kind, x.Item.IsIncome, x.Item.Reason,
                    Description: x.Key?.Description ?? PluggyFinancialMapper.Normalize(x.Item.Description), Operation: PluggyOperationCodes.Normalize(x.Item.OperationType), x.Item.MerchantCategoryCode, Store: false))
            .Where(group => group.Key.Description.Length > 0 && group.Count() > 1)
            .OrderByDescending(group => SharedKey(group) is not null).ThenByDescending(group => group.Key.Store).ThenByDescending(group => group.Count()).ThenBy(group => group.Key.Description, StringComparer.Ordinal).ThenBy(group => group.Key.AccountLinkId)
            .Take(MaxGroups)
            .Select(group =>
            {
                var items = group.Select(x => x.Item).ToList();
                var key = SharedKey(group);
                return new ClassificationReviewGroup(group.Key.AccountLinkId, items[0].AccountLabel, group.Key.Store ? group.Key.Description : items[0].Description, group.Key.Reason,
                    group.Key.IsIncome, items.Count, Money.Format(items.Sum(item => item.Amount)),
                    items.Count <= MaxBatchSize ? items.Select(item => item.PostingId).Order().ToList() : null, key is not null,
                    items.OrderByDescending(item => item.Date).ThenBy(item => item.PostingId).Take(3)
                        .Select(item => new ClassificationReviewSample(item.Date, item.Description, Money.Format(item.Amount))).ToList(),
                    key is not null && suggestions is not null && suggestions.TryGetValue(key.Value, out var suggested) ? suggested : null,
                    !group.Key.Store ? null : items.OrderByDescending(item => item.Date).ThenBy(item => item.PostingId)
                        .Select(item => new ClassificationReviewGroupItem(item.PostingId, item.Date, item.Description, Money.Format(item.Amount), BankHintOf(item))).ToList());
            })
            .ToList();

    /// <summary>Loja de marketplace da despesa. Quando o banco informa estabelecimento e ramo, vale a identidade dele, que pode ensinar.</summary>
    private static string? StoreOf(PluggyCategorizationCandidate item, CategoryLearningKey? key) =>
        item.IsIncome || key is not null ? null : FinancialExternalCategoryCatalog.MarketplaceStore(PluggyFinancialMapper.Normalize(item.Description));

    private static string? BankHintOf(PluggyCategorizationCandidate item) =>
        item.Reason is { } reason && reason.StartsWith(PluggyCategorizationService.UnmatchedSourcePrefix, StringComparison.Ordinal) ? reason[PluggyCategorizationService.UnmatchedSourcePrefix.Length..] : null;

    /// <summary>A identidade comum a todo o grupo, ou nula quando ele não pode ensinar uma categoria.</summary>
    private static CategoryLearningKey? SharedKey(IEnumerable<(PluggyCategorizationCandidate Item, CategoryLearningKey? Key)> group) =>
        group.Select(x => x.Key).Distinct().ToList() is [{ } only] ? only : null;
}
