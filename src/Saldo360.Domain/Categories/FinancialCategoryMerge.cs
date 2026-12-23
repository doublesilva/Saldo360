using Saldo360.Domain.Common;

namespace Saldo360.Domain.Categories;

/// <summary>
/// FINUX-59: fusão de uma categoria em outra. Muda só a categoria dos registros, nunca valor, data ou fatura. A de origem fica inativa e, enquanto a fusão valer, a classificação
/// automática que procura o nome dela usa a de destino. Os registros alterados ficam em <see cref="FinancialCategoryMergeItem"/>, para poder desfazer.
/// </summary>
public sealed class FinancialCategoryMerge : Entity
{
    private FinancialCategoryMerge() { }

    public Guid WorkspaceId { get; private init; }
    public Guid SourceCategoryId { get; private init; }
    public Guid TargetCategoryId { get; private init; }
    /// <summary>Situação da origem antes da fusão: desfazer devolve a mesma.</summary>
    public bool SourceWasActive { get; private init; }
    /// <summary>Registros mostrados na prévia e alterados pela fusão.</summary>
    public int RecordCount { get; private init; }
    public DateTimeOffset CreatedAt { get; private init; }
    public Guid CreatedByUserId { get; private init; }
    public DateTimeOffset? UndoneAt { get; private set; }
    public Guid? UndoneByUserId { get; private set; }

    public static FinancialCategoryMerge Create(FinancialCategory source, FinancialCategory target, int recordCount, Guid userId, DateTimeOffset now)
    {
        if (source.Id == target.Id || source.WorkspaceId != target.WorkspaceId || source.Type != target.Type) throw new ArgumentException("Fusão de categorias inválida.");
        return new()
        {
            WorkspaceId = source.WorkspaceId, SourceCategoryId = source.Id, TargetCategoryId = target.Id, SourceWasActive = source.IsActive, RecordCount = recordCount,
            CreatedAt = now, CreatedByUserId = userId,
        };
    }

    public void Undo(Guid userId, DateTimeOffset now)
    {
        if (UndoneAt is not null) throw new InvalidOperationException("Esta fusão já foi desfeita.");
        UndoneAt = now;
        UndoneByUserId = userId;
    }
}

/// <summary>Um registro alterado pela fusão: em qual origem (<see cref="Slot"/>) e qual linha. <see cref="RemovedRow"/> guarda por inteiro a meta que deixou de valer.</summary>
public sealed class FinancialCategoryMergeItem : Entity
{
    public const int SlotMaxLength = 40;

    private FinancialCategoryMergeItem() { Slot = string.Empty; }

    public Guid WorkspaceId { get; private init; }
    public Guid MergeId { get; private init; }
    public string Slot { get; private init; }
    public Guid RecordId { get; private init; }
    public string? RemovedRow { get; private init; }

    /// <summary>A gravação em massa é feita direto no banco; este construtor serve a cargas e testes.</summary>
    public static FinancialCategoryMergeItem Create(FinancialCategoryMerge merge, string slot, Guid recordId, string? removedRow = null) =>
        new() { WorkspaceId = merge.WorkspaceId, MergeId = merge.Id, Slot = slot, RecordId = recordId, RemovedRow = removedRow };
}
