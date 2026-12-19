using System.Data;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application;
using Saldo360.Application.Accounts;
using Saldo360.Application.Calendar;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.MonthlyPlan;

namespace Saldo360.Infrastructure.Persistence;

/// <summary>Uma transação RepeatableRead somente leitura com todas as janelas de reaproveitamento da requisição abertas.</summary>
internal sealed class ConsistentReads(
    Saldo360DbContext db, IRequestReadSharing repeatedReads, IAccountListSharing accounts, IIncomeForecastSharing incomeForecasts, ICalendarSnapshotSharing calendar, ICardFactsSharing cards)
    : IConsistentReads
{
    public bool Enabled { get; set; } = true;

    public async Task<T> RunAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken)
    {
        // Quem já abriu uma transação escolheu a própria visão: nada a acrescentar.
        if (!Enabled || db.Database.CurrentTransaction is not null) return await read();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", cancellationToken);
        // Uma janela já aberta por fora pode guardar dados de antes desta transação.
        accounts.Invalidate();
        incomeForecasts.Invalidate();
        calendar.Invalidate();
        cards.Invalidate();
        using var sharedRepeatedReads = repeatedReads.Begin();
        using var sharedAccounts = accounts.Begin();
        using var sharedIncomeForecasts = incomeForecasts.Begin();
        using var sharedCalendar = calendar.Begin();
        using var sharedCards = cards.Begin();
        var result = await read();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
