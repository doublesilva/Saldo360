using Saldo360.Domain.Common;

namespace Saldo360.Domain.Transfers;

/// <summary>
/// Regra "todo mês" de uma transferência entre contas próprias. Ela só gera <see cref="FinancialPlannedTransfer"/> (uma por mês, no mesmo dia; em mês mais curto, no último dia) e nunca
/// transferência nem lançamento. Não se edita: para mudar valor, dia ou contas, encerra-se a regra e cria-se outra, e o que já aconteceu fica como estava.
/// </summary>
public sealed class FinancialPlannedTransferRecurrence : Entity
{
    /// <summary>Quantos meses à frente ficam previstos, contando o atual: cobre com folga o horizonte das projeções.</summary>
    public const int HorizonMonths = 12;

    private FinancialPlannedTransferRecurrence() => Description = string.Empty;

    public Guid WorkspaceId { get; private init; }
    public Guid SourceAccountId { get; private init; }
    public Guid DestinationAccountId { get; private init; }
    public decimal Amount { get; private init; }
    public DateOnly FirstDate { get; private init; }
    public string Description { get; private init; }
    public DateTimeOffset CreatedAt { get; private init; }
    public Guid CreatedByUserId { get; private init; }
    public DateTimeOffset? EndedAt { get; private set; }
    public Guid? EndedByUserId { get; private set; }

    public static FinancialPlannedTransferRecurrence Create(Guid workspaceId, TransferDetails details, Guid userId, DateTimeOffset now) => new()
    {
        WorkspaceId = workspaceId, SourceAccountId = details.SourceAccountId, DestinationAccountId = details.DestinationAccountId, Amount = details.Amount,
        FirstDate = details.TransferDate, Description = details.Description, CreatedAt = now, CreatedByUserId = userId,
    };

    /// <summary>Datas da regra até o fim do horizonte. Parte sempre do dia original: 31/01, 28/02, 31/03.</summary>
    public IEnumerable<DateOnly> Dates(DateOnly today)
    {
        var until = new DateOnly(today.Year, today.Month, 1).AddMonths(HorizonMonths);
        for (var number = 0; FirstDate.AddMonths(number) < until; number++) yield return FirstDate.AddMonths(number);
    }

    public bool End(Guid userId, DateTimeOffset now)
    {
        if (EndedAt is not null) return false;
        EndedAt = now;
        EndedByUserId = userId;
        return true;
    }
}
