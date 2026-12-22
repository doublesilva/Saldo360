using Saldo360.Domain.Categories;

namespace Saldo360.Application.Classification;

public interface IExpenseNatureBatchRepository
{
    /// <summary>
    /// Grava o tipo em todos os registros ou em nenhum. Falso quando algum deixou de estar ativo e sem tipo desde a leitura: a escolha feita em outra aba é preservada.
    /// Só o tipo muda; valor, data, conta, fatura e categoria ficam como estão.
    /// </summary>
    Task<bool> ApplyAsync(Guid workspaceId, Guid userId, IReadOnlyCollection<Guid> transactionIds, IReadOnlyCollection<Guid> purchaseIds, ExpenseNature nature, DateTimeOffset now, CancellationToken ct);
}
