using Saldo360.Application.Classification;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Pluggy;

namespace Saldo360.Application.Pluggy;

/// <summary>Lançamento (receita/despesa bancária ou compra de cartão) gerado pela Pluggy e o que se sabe sobre sua categoria hoje.</summary>
public sealed class PluggyCategorizationCandidate
{
    public Guid PostingId { get; init; }
    public Guid AccountLinkId { get; init; }
    public string? AccountLabel { get; init; }
    public string? MerchantName { get; init; }
    public string? MerchantCategory { get; init; }
    public string? MerchantCategoryCode { get; init; }
    public PluggyPostingKind Kind { get; init; }
    public bool IsIncome { get; init; }
    public string Description { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public DateOnly Date { get; init; }
    public string? ExternalCategory { get; init; }
    public string? OperationType { get; init; }
    /// <summary>Categoria atual no núcleo financeiro (lançamento ou compra). Se diferir do rastro, alguém a alterou pelas telas.</summary>
    public Guid? CurrentCategoryId { get; init; }
    /// <summary>Lançamento (banco) ou compra (cartão) gerado: é nele que a classificação é corrigida.</summary>
    public Guid? RecordId { get; init; }
    public Guid? CardId { get; init; }
    /// <summary>Total de parcelas informado pelo banco (compra parcelada); base da identidade da série.</summary>
    public int? TotalInstallments { get; init; }
    public Domain.Categories.ExpenseNature Nature { get; init; }
    /// <summary>A categoria atual é o marcador "Outros" que a compra de cartão recebe por não poder ficar sem categoria.</summary>
    public bool CurrentIsFallback { get; init; }
    public Guid? PostingCategoryId { get; init; }
    public Guid? LearnedMerchantCategoryId { get; init; }
    public Guid? EffectiveLearnedCategoryId => LearnedMerchantCategoryId ?? PostingCategoryId;
    public PluggyCategorySource Source { get; init; }
    public bool NeedsReview { get; init; }
    public DateTimeOffset? ClassifiedAt { get; init; }
    public string? MethodVersion { get; init; }
    public string? Reason { get; init; }

    public bool IsCardPurchase => Kind == PluggyPostingKind.CardPurchase;

    public (Guid AccountLinkId, string Name, string Category, string Description)? MerchantLearningKey =>
        IsCardPurchase && !IsIncome && AccountLinkId != Guid.Empty
        && PluggyFinancialMapper.Normalize(MerchantName) is { Length: >= 4 } name
        && PluggyFinancialMapper.Normalize(MerchantCategory) is { Length: > 0 } category
        && !category.Contains("marketplace", StringComparison.Ordinal)
        && PluggyFinancialMapper.Normalize(Description) is { Length: >= 4 } description
            ? (AccountLinkId, name, category, description) : null;

    /// <summary>
    /// Identidade da compra parcelada importada: cartão + descrição sem o sufixo de parcela + total de parcelas + valor. Não exige a parcela 1: uma compra anterior ao Saldo360 é identificada
    /// por qualquer parcela observada. Compras paralelas com descrição igual mas valor ou total diferentes são séries distintas.
    /// </summary>
    public string? SeriesKey => IsCardPurchase && CardId is { } card && TotalInstallments is > 1
        ? $"{card:N}|{Saldo360.Application.CreditCards.Projection.CardInstallmentProjector.BaseKey(Description)}|{TotalInstallments}|{Amount:0.00}" : null;
    public bool AiAttempted => MethodVersion?.StartsWith("ai:", StringComparison.Ordinal) == true;

    /// <summary>
    /// Categoria definida pelo usuário: escolha registrada no rastro ou alteração direta no lançamento/compra (a categoria atual não é a que a
    /// integração aplicou). É preservada sempre, inclusive em novas sincronizações e execuções.
    /// </summary>
    public bool IsManual => Source == PluggyCategorySource.User
        || (CurrentCategoryId is { } current && current != PostingCategoryId && !(CurrentIsFallback && PostingCategoryId is null));

    /// <summary>Categoria que a integração aplicou (ou o próprio rastro dela).</summary>
    public bool HasAutomaticCategory => !IsManual && PostingCategoryId is not null && Source != PluggyCategorySource.None;
}

/// <summary>Decisão a persistir: categoria existente (<see cref="CategoryId"/>), categoria canônica a criar (<see cref="ProposedName"/>) ou nenhuma (apenas registra a avaliação).</summary>
public sealed record PluggyCategoryDecision(Guid PostingId, Guid? CategoryId, string? ProposedName, CategoryType? ProposedType, PluggyCategorySource Source,
    string Method, string? Reason, bool NeedsReview, Guid? ExpectedCurrentCategoryId, IReadOnlyList<Guid>? MerchantEvidenceIds = null);

public sealed record PluggyCategorizationApplied(int Applied, int Recorded, int SkippedChanged, int CategoriesCreated);

/// <summary>Lançamentos Pluggy por origem da categoria. <c>Rule</c> = regra definiu a categoria ou determinou que não é consumo (sem categoria, sem pendência); <c>NeedsReview</c> = sem categoria segura; <c>NotEvaluated</c> = ainda não avaliados.</summary>
public sealed record PluggyCategorizationCounts(int Total, int Manual, int Pluggy, int Rule, int Ai, int NeedsReview, int NotEvaluated);

public interface IPluggyCategorizationRepository
{
    Task<IReadOnlyList<PluggyCategorizationCandidate>> ListCandidatesAsync(Guid workspaceId, CancellationToken ct);
    Task<IReadOnlyList<MappableCategory>> ListCategoriesAsync(Guid workspaceId, CancellationToken ct);
    /// <summary>
    /// Persiste as decisões numa transação serializada por orçamento, revalidando cada uma: categoria do usuário ou alterada depois da leitura é
    /// preservada; categoria inexistente, de outro orçamento, inativa ou de tipo incompatível é recusada. Nunca altera valores, datas, contas ou saldos.
    /// </summary>
    Task<PluggyCategorizationApplied> ApplyAsync(Guid workspaceId, Guid userId, IReadOnlyList<PluggyCategoryDecision> decisions, DateTimeOffset now, CancellationToken ct);
    Task<PluggyCategorizationCounts> CountAsync(Guid workspaceId, CancellationToken ct);
    Task<int> RevokeMerchantLearningAsync(Guid workspaceId, Guid postingId, CancellationToken ct);
    Task<int> EditMerchantLearningAsync(Guid workspaceId, Guid postingId, Guid categoryId, CancellationToken ct);
}

public sealed record PluggyCategorizationRequest(bool UseAi, bool ConfirmExternal, bool Force);

public sealed record PluggyCategorizationAiStatus(bool Available, string? Model, string? Reason);

public sealed record PluggyCategorizationOverview(PluggyCategorizationCounts Counts, PluggyCategorizationAiStatus Ai);

public sealed record PluggyCategorizationResult(int Considered, int Manual, int Pluggy, int Rule, int Ai, int Unresolved, int CategoriesCreated, int SkippedChanged,
    int AiItemsSent, int AiCalls, int InputTokens, int OutputTokens, decimal EstimatedCostUsd, string? AiStoppedBecause, string? AiFailure, string? Model,
    PluggyCategorizationCounts Counts, int Inherited = 0, int Series = 0);

public enum PluggyCategorizationOutcome { Ok, ConfirmationRequired, AiUnavailable }

public sealed record PluggyCategorizationOutcomeResult(PluggyCategorizationOutcome Outcome, PluggyCategorizationResult? Result);

public interface IPluggyCategorizationService
{
    Task<PluggyCategorizationOverview> GetOverviewAsync(Guid workspaceId, CancellationToken ct);
    Task<int> ApplyLearnedMerchantsAsync(Guid workspaceId, Guid userId, DateTimeOffset now, CancellationToken ct);
    Task<PluggyCategorizationOutcomeResult> RunAsync(Guid workspaceId, Guid userId, PluggyCategorizationRequest request, DateTimeOffset now, CancellationToken ct);
}

/// <summary>
/// Categorização dos lançamentos que a Pluggy gerou (retroativa e a qualquer momento, sempre sob demanda). Ordem fixa: preserva escolha manual →
/// regras do domínio → categoria da Pluggy (criando a categoria canônica só quando o catálogo é inequívoco) → IA somente para o que restou, e só
/// com confirmação explícita. Falha da IA nunca desfaz o que foi classificado localmente nem afeta a sincronização.
/// </summary>
public sealed class PluggyCategorizationService(IPluggyCategorizationRepository repository, IFinancialClassificationService classifier, IFinancialClassificationModel model) : IPluggyCategorizationService
{
    public async Task<PluggyCategorizationOverview> GetOverviewAsync(Guid workspaceId, CancellationToken ct) =>
        new(await repository.CountAsync(workspaceId, ct), new(model.IsAvailable, model.IsAvailable ? model.ModelName : null, model.IsAvailable ? null : "AiNotConfigured"));

    public async Task<int> ApplyLearnedMerchantsAsync(Guid workspaceId, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var candidates = await repository.ListCandidatesAsync(workspaceId, ct);
        var donors = candidates.Where(c => c.Source == PluggyCategorySource.User && c.MethodVersion == PluggyPosting.MerchantLearningMethod
                && c.PostingCategoryId is not null && c.CurrentCategoryId == c.PostingCategoryId && c.MerchantLearningKey is not null)
            .GroupBy(c => c.MerchantLearningKey!.Value)
            .Select(g => (g.Key, Categories: g.Select(c => c.EffectiveLearnedCategoryId!.Value).Distinct().ToList(), Ids: g.Select(c => c.PostingId).ToList()))
            .Where(g => g.Categories.Count == 1)
            .ToDictionary(g => g.Key, g => (Category: g.Categories[0], g.Ids));
        if (donors.Count == 0) return 0;
        var decisions = candidates.Where(c => !c.IsManual && !c.HasAutomaticCategory && c.MerchantLearningKey is not null
                && FinancialClassificationRules.Evaluate(ToInput(c)) is null)
            .Where(c => donors.ContainsKey(c.MerchantLearningKey!.Value))
            .Select(c =>
            {
                var evidence = donors[c.MerchantLearningKey!.Value];
                return new PluggyCategoryDecision(c.PostingId, evidence.Category, null, null, PluggyCategorySource.Rule,
                    "rule:learned-merchant:v1", "Categoria ensinada nesta conta para o mesmo estabelecimento", false, c.CurrentCategoryId, evidence.Ids);
            }).ToList();
        return decisions.Count == 0 ? 0 : (await repository.ApplyAsync(workspaceId, userId, decisions, now, ct)).Applied;
    }

    public async Task<PluggyCategorizationOutcomeResult> RunAsync(Guid workspaceId, Guid userId, PluggyCategorizationRequest request, DateTimeOffset now, CancellationToken ct)
    {
        if (request.UseAi && !request.ConfirmExternal) return new(PluggyCategorizationOutcome.ConfirmationRequired, null);

        var learned = await ApplyLearnedMerchantsAsync(workspaceId, userId, now, ct);
        var candidates = await repository.ListCandidatesAsync(workspaceId, ct);
        var manual = candidates.Count(c => c.IsManual);
        // Reavalia o que ainda não tem categoria da integração; com "force", também o que a integração já havia classificado (nunca o manual).
        var targets = candidates.Where(c => !c.IsManual && (request.Force || !c.HasAutomaticCategory)).ToList();

        var categories = await repository.ListCategoriesAsync(workspaceId, ct);
        const int created = 0; // a categorização nunca cria categorias

        // Compra parcelada = UMA classificação por série: herda a categoria já conhecida da série; sem ela, só um representante é classificado (IA inclusive) e o resultado vale para as demais parcelas.
        var (classifyTargets, inherited, seriesMembers) = GroupBySeries(candidates, targets);
        var local = Classify(classifyTargets, categories);
        // Categorizar nunca altera o catálogo: a categoria que a origem aponta e que o orçamento não tem (ou tem inativa) fica só como informação de
        // origem no movimento importado, e o movimento segue sem categoria local, para revisão. O usuário cria a categoria ou usa "Adicionar categorias padrão".
        local = local.Select(o => o.CategoryId is null && o.ProposedName is not null
            ? o with { ProposedName = null, ProposedType = null, NeedsReview = true, Reason = $"Categoria de origem sem correspondente local ativa: {o.ProposedName}" }
            : o).ToList();

        var byKey = targets.ToDictionary(t => t.PostingId.ToString("N"));
        var final = local.ToDictionary(o => o.Key);
        FinancialAiClassification? ai = null;
        var usage = new FinancialClassificationUsage(0, 0, 0, 0, 0m, null, null, null);
        if (request.UseAi)
        {
            // Só vai à IA o que continua sem categoria e sem regra, e que ainda não foi tentado (salvo "force").
            var pending = local.Where(o => o.NeedsAi || (o.Source is null && o.NeedsReview)).Where(o => request.Force || !byKey[o.Key].AiAttempted).ToList();
            if (!model.IsAvailable)
                usage = new(0, 0, 0, 0, 0m, "AiUnavailable", null, null);
            else if (pending.Count > 0)
            {
                ai = await classifier.ClassifyWithAiAsync(pending.Select(o => ToInput(byKey[o.Key])).ToList(), categories, ct);
                usage = ai.Usage;
                foreach (var outcome in ai.Outcomes) final[outcome.Key] = outcome;
            }
        }

        // Sugestão de categoria nova da IA não é cadastro autorizado: o classificador já a devolve como revisão e nada é criado aqui.

        // Parcelas da mesma série recebem o resultado do representante (nunca uma nova chamada à IA).
        foreach (var (representative, members) in seriesMembers)
            if (final.TryGetValue(representative, out var outcomeOfSeries))
                foreach (var member in members) final[member.PostingId.ToString("N")] = outcomeOfSeries with { Key = member.PostingId.ToString("N") };
        var decisions = new List<PluggyCategoryDecision>(inherited);
        int byPluggy = 0, byRule = 0, byAi = 0, unresolved = 0;
        foreach (var (key, outcome) in final)
        {
            if (outcome.Method == FinancialClassificationService.SkippedMethod) continue; // não tentado: continua elegível numa próxima execução
            var candidate = byKey[key];
            // Reavaliar nunca remove uma categoria que a integração já aplicou: sem resultado novo, o que existe permanece.
            if (outcome.CategoryId is null && candidate.HasAutomaticCategory) continue;
            var source = outcome.Source switch
            {
                FinancialClassificationSource.Pluggy => PluggyCategorySource.Pluggy,
                FinancialClassificationSource.Rule => PluggyCategorySource.Rule,
                FinancialClassificationSource.AI => PluggyCategorySource.AI,
                _ => PluggyCategorySource.Rule,
            };
            var needsReview = outcome.CategoryId is null && outcome.NeedsReview;
            if (Unchanged(candidate, outcome, source, needsReview)) continue;
            switch (outcome)
            {
                case { CategoryId: not null, Source: FinancialClassificationSource.Pluggy }: byPluggy++; break;
                case { CategoryId: not null, Source: FinancialClassificationSource.AI }: byAi++; break;
                case { Source: FinancialClassificationSource.Rule }: byRule++; break;
                default: unresolved++; break;
            }
            decisions.Add(new(candidate.PostingId, outcome.CategoryId, null, null, source, outcome.Method, outcome.Reason, needsReview, candidate.CurrentCategoryId));
        }
        var applied = decisions.Count == 0 ? new PluggyCategorizationApplied(0, 0, 0, 0) : await repository.ApplyAsync(workspaceId, userId, decisions, now, ct);

        var counts = await repository.CountAsync(workspaceId, ct);
        return new(PluggyCategorizationOutcome.Ok, new(targets.Count + learned, manual, byPluggy, byRule + learned, byAi, unresolved,
            created, applied.SkippedChanged, usage.Items, usage.Calls, usage.InputTokens, usage.OutputTokens, usage.EstimatedCostUsd, usage.StoppedBecause, usage.FailureCode, usage.Model, counts, inherited.Count, seriesMembers.Count));
    }

    /// <summary>
    /// Separa o que vai ao classificador do que a série já resolve. Categoria conhecida da série: manual prevalece sobre a automática; duas categorias diferentes = série ambígua, cada parcela segue o fluxo normal.
    /// Sem categoria conhecida: o representante mais antigo é classificado e as demais parcelas copiam o resultado.
    /// </summary>
    private static (List<PluggyCategorizationCandidate> Classify, List<PluggyCategoryDecision> Inherited, Dictionary<string, List<PluggyCategorizationCandidate>> Members) GroupBySeries(
        IReadOnlyList<PluggyCategorizationCandidate> candidates, IReadOnlyList<PluggyCategorizationCandidate> targets)
    {
        var classify = new List<PluggyCategorizationCandidate>(); var inherited = new List<PluggyCategoryDecision>(); var members = new Dictionary<string, List<PluggyCategorizationCandidate>>();
        var known = candidates.Where(c => c.SeriesKey is not null).GroupBy(c => c.SeriesKey!).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var group in targets.GroupBy(t => t.SeriesKey))
        {
            if (group.Key is null) { classify.AddRange(group); continue; }
            var manual = known[group.Key].Where(c => c.IsManual && !c.CurrentIsFallback && c.CurrentCategoryId is not null).Select(c => c.CurrentCategoryId!.Value).Distinct().ToList();
            var automatic = known[group.Key].Where(c => c.HasAutomaticCategory && !c.NeedsReview && !c.CurrentIsFallback).Select(c => c.PostingCategoryId!.Value).Distinct().ToList();
            var donors = manual.Count > 0 ? manual : automatic;
            if (donors.Count > 1) { classify.AddRange(group); continue; }
            if (donors.Count == 1)
            {
                var source = manual.Count > 0 ? PluggyCategorySource.Mapped : known[group.Key].First(c => c.PostingCategoryId == donors[0] && c.HasAutomaticCategory).Source;
                foreach (var t in group) inherited.Add(new(t.PostingId, donors[0], null, null, source, "series:inherited", "Herdada da série da compra parcelada", false, t.CurrentCategoryId));
                continue;
            }
            var ordered = group.OrderBy(t => t.Date).ThenBy(t => t.PostingId).ToList();
            classify.Add(ordered[0]);
            if (ordered.Count > 1) members[ordered[0].PostingId.ToString("N")] = ordered.Skip(1).ToList();
        }
        return (classify, inherited, members);
    }

    private IReadOnlyList<FinancialClassificationOutcome> Classify(IReadOnlyList<PluggyCategorizationCandidate> targets, IReadOnlyCollection<MappableCategory> categories) =>
        classifier.ClassifyLocal(targets.Select(ToInput).ToList(), categories);

    private static FinancialClassificationInput ToInput(PluggyCategorizationCandidate c) =>
        new(c.PostingId.ToString("N"), c.Description, c.Amount, c.Date, c.IsIncome ? FinancialMovementKind.Income : FinancialMovementKind.Expense, c.ExternalCategory, c.OperationType, "Pluggy",
            IsCardPurchase: c.IsCardPurchase, MerchantCategoryCode: c.MerchantCategoryCode);

    /// <summary>Evita reescrever (e mudar a data de avaliação) quando o resultado é igual ao que já está gravado.</summary>
    private static bool Unchanged(PluggyCategorizationCandidate c, FinancialClassificationOutcome outcome, PluggyCategorySource source, bool needsReview) =>
        outcome.CategoryId == c.PostingCategoryId && c.ClassifiedAt is not null && c.MethodVersion == outcome.Method && c.NeedsReview == needsReview
        && c.Reason == outcome.Reason && (outcome.CategoryId is null ? c.Source == PluggyCategorySource.None : c.Source == source);
}
