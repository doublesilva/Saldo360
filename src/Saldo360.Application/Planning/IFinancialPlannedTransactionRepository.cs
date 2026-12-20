using Saldo360.Application.Transactions;
using Saldo360.Domain.Planning;
using Saldo360.Domain.Transactions;

namespace Saldo360.Application.Planning;

public interface IFinancialPlannedTransactionRepository : IReferenceLookup
{
    Task AddAsync(FinancialPlannedTransaction planned, CancellationToken cancellationToken);

    /// <param name="today">Dia corrente (America/Sao_Paulo), que decide a situação.</param>
    Task<FinancialPlannedTransactionDto?> GetAsync(Guid workspaceId, Guid plannedId, DateOnly today, CancellationToken cancellationToken);

    Task<PlannedTransactionPage> ListAsync(Guid workspaceId, PlannedTransactionFilter filter, DateOnly today, CancellationToken cancellationToken);

    /// <summary>
    /// Executa <paramref name="work"/> numa transação de banco com a linha da previsão bloqueada
    /// (<c>SELECT … FOR UPDATE</c>): realizar, editar e cancelar a previsão e cancelar o lançamento vinculado ficam
    /// serializados. Previsão inexistente na família → <paramref name="work"/> recebe null. Ao terminar, grava as
    /// alterações rastreadas e confirma; se <paramref name="work"/> lançar, desfaz tudo. Violação do índice de
    /// realização ativa única vira <see cref="RealizationConflictException"/>.
    /// </summary>
    Task<T> RunLockedAsync<T>(
        Guid workspaceId, Guid plannedId, Func<IPlannedTransactionLock?, Task<T>> work, CancellationToken cancellationToken);

    /// <summary>Movimentações importadas, sem vínculo, que podem quitar a previsão (<see cref="PlannedSettlementCandidateRule"/>); mais próximas do valor primeiro.</summary>
    Task<IReadOnlyList<PlannedSettlementCandidateDto>> ListSettlementCandidatesAsync(Guid workspaceId, Guid plannedId, CancellationToken cancellationToken);
}

/// <summary>Previsão bloqueada e seu lançamento efetivo ativo, ambos carregados depois do bloqueio (dados atuais).</summary>
public interface IPlannedTransactionLock
{
    /// <summary>A previsão (rastreada para alteração).</summary>
    FinancialPlannedTransaction Planned { get; }

    /// <summary>Lançamento vinculado NÃO cancelado (rastreado), ou null se a previsão não está realizada.</summary>
    FinancialTransaction? ActiveRealization { get; }

    /// <summary>Inclui o lançamento efetivo novo, gravado na mesma transação.</summary>
    void AddRealization(FinancialTransaction transaction);

    /// <summary>Movimentação importada do banco vinculada à previsão (quitação ativa), ou null.</summary>
    PlannedRealizationDto? BankSettlement { get; }

    /// <summary>A movimentação, se ainda for candidata a quitar esta previsão (relida dentro da transação).</summary>
    Task<PlannedSettlementCandidateDto?> FindSettlementCandidateAsync(Guid transactionId, CancellationToken cancellationToken);

    /// <summary>Vincula a movimentação à previsão como quitação manual, gravada na mesma transação.</summary>
    void AddBankSettlement(Guid transactionId, DateTimeOffset now);

    /// <summary>Desfaz a quitação ativa (o vínculo é marcado como removido, não apagado), gravado na mesma transação.</summary>
    Task RemoveBankSettlementAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>O banco recusou o vínculo: a movimentação ou a previsão acabou de ser vinculada por outra operação.</summary>
public sealed class BankSettlementConflictException(Exception inner)
    : Exception("A movimentação ou a previsão já tem vínculo ativo.", inner);

/// <summary>O banco recusou uma segunda realização ativa da mesma previsão (corrida perdida).</summary>
public sealed class RealizationConflictException(Exception inner)
    : Exception("A previsão já tem um lançamento efetivo ativo.", inner);
