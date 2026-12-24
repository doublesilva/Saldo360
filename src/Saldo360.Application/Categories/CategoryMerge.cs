using Saldo360.Domain.Categories;

namespace Saldo360.Application.Categories;

/// <summary>Qual meta continua valendo quando as duas categorias têm meta.</summary>
public enum CategoryMergeGoals { Source, Target }

/// <summary>Uma das categorias da fusão, com o que decide se elas podem ser juntadas. <c>ExcludedFromRevenue</c>, <c>IsEssential</c> e <c>IsIndependentIncome</c> são o efeito real (a principal vale para as subcategorias).</summary>
public sealed record CategoryMergeSide(Guid Id, string Label, CategoryType Type, bool IsAvailable, int SubcategoryCount, bool ExcludedFromRevenue, bool IsEssential, bool IsIndependentIncome,
    bool AlreadyMerged, bool InFoodProvision, bool IsUnclassifiedMarker, bool HasGoals);

/// <summary>
/// Efeito de juntar <c>Source</c> em <c>Target</c>, sem alterar nada. <c>Blocker</c> = por que não é possível. <c>TotalRecords</c> volta no pedido da fusão, que é recusada se
/// algo mudou depois da prévia. <c>GoalsChoiceRequired</c> = as duas têm meta; <c>CanKeepSourceGoals</c> é falso quando a principal ou uma subcategoria do destino já tem meta
/// (o mesmo gasto contaria duas vezes).
/// </summary>
public sealed record CategoryMergePreviewDto(CategoryMergeSide Source, CategoryMergeSide Target, IReadOnlyList<CategoryReferenceDto> Changes, int OfficialInvoiceRecords,
    bool GoalsChoiceRequired, bool CanKeepSourceGoals, string? Blocker)
{
    public int TotalRecords => Changes.Sum(c => c.Count);
}

public sealed record CategoryMergeDto(Guid Id, Guid SourceCategoryId, string Source, Guid TargetCategoryId, string Target, int RecordCount, DateTimeOffset CreatedAt, string? UndoBlocker);

/// <summary>Resultado de desfazer: quantos registros voltaram e quantos ficaram, porque foram reclassificados ou excluídos depois da fusão.</summary>
public sealed record CategoryMergeUndoDto(int Restored, int Kept);

public enum CategoryMergeOutcome
{
    Done,
    /// <summary>Orçamento, categoria ou fusão inexistente, ou usuário sem participação (404).</summary>
    NotFound,
    /// <summary>Pedido incompleto (400).</summary>
    Invalid,
    /// <summary>As regras impedem a fusão ou o desfazer (409).</summary>
    Refused,
    /// <summary>Os registros mudaram depois da prévia (409): nada foi alterado.</summary>
    PreviewChanged,
    /// <summary>O total de algum mês mudaria (409): tudo foi cancelado.</summary>
    TotalsChanged,
}

public sealed record CategoryMergeResult(CategoryMergeOutcome Outcome, CategoryMergeDto? Merge = null, CategoryMergeUndoDto? Undo = null, string? Reason = null)
{
    public static CategoryMergeResult NotFound { get; } = new(CategoryMergeOutcome.NotFound);
    public static CategoryMergeResult PreviewChanged { get; } = new(CategoryMergeOutcome.PreviewChanged, Reason: "Os registros mudaram depois da prévia. Confira os números de novo.");
    public static CategoryMergeResult TotalsChanged { get; } = new(CategoryMergeOutcome.TotalsChanged, Reason: "O total de algum mês mudaria, então nada foi alterado.");
    public static CategoryMergeResult Refused(string reason) => new(CategoryMergeOutcome.Refused, Reason: reason);
    public static CategoryMergeResult Invalid(string reason) => new(CategoryMergeOutcome.Invalid, Reason: reason);
}

/// <summary>Quando duas categorias podem ser juntadas sem mudar o total de nenhum mês. Puro: a mesma regra vale na prévia e dentro da transação da fusão.</summary>
public static class CategoryMergeRules
{
    public static string? Blocker(CategoryMergeSide source, CategoryMergeSide target)
    {
        if (source.Id == target.Id) return "Escolha uma categoria diferente.";
        if (source.Type != target.Type) return "Só é possível juntar categorias do mesmo tipo: despesa com despesa, receita com receita.";
        if (source.AlreadyMerged) return "Esta categoria já foi juntada a outra. Desfaça essa fusão antes.";
        if (!target.IsAvailable) return "A categoria de destino está inativa.";
        if (source.SubcategoryCount > 0) return "Esta categoria tem subcategorias. Junte ou exclua as subcategorias antes.";
        if (source.IsUnclassifiedMarker || target.IsUnclassifiedMarker) return "“Outros” marca o que ainda não foi classificado e não pode ser juntada.";
        if (source.ExcludedFromRevenue != target.ExcludedFromRevenue) return "Uma delas conta como receita e a outra não: juntar mudaria o total de receitas.";
        if (source.InFoodProvision != target.InFoodProvision) return "Só uma delas faz parte da provisão de alimentação: juntar mudaria a projeção. Ajuste a provisão em Configurações antes.";
        return null;
    }
}
