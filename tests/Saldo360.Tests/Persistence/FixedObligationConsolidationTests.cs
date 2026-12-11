using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using Saldo360.Application.Calendar;
using Saldo360.Application.Budgets;
using Saldo360.Application.Recurrences;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Families;
using Saldo360.Domain.Planning;
using Saldo360.Domain.Recurrences;
using Saldo360.Domain.Transactions;
using Saldo360.Domain.Workspaces;
using Saldo360.Infrastructure.Accounts;
using Saldo360.Infrastructure.Budgets;
using Saldo360.Infrastructure.Calendar;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Infrastructure.Recurrences;
using Saldo360.Infrastructure.Users;
using Saldo360.Infrastructure.Workspaces;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Persistence;

/// <summary>
/// Consolidação de despesas fixas no PostgreSQL real, com "hoje" fixo (01/11/2026): previsto x realizado vinculado, exceção de competência,
/// histórico a revisar, ocorrências virtuais, vínculo automático, unicidade e isolamento entre workspaces. Tudo determinístico.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Recurrences")]
[Trait("Area", "Planning")]
[Trait("Dependency", "PostgreSQL")]
public sealed class FixedObligationConsolidationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 11, 1);
    private static readonly DateOnly NovFirst = new(2026, 11, 1);
    private static readonly DateOnly NovLast = new(2026, 11, 30);
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private string _cs = null!;
    private Guid _user;
    private FinancialWorkspace _ws = null!;
    private FinancialWorkspace _other = null!;
    private FinancialAccount _account = null!;
    private FinancialCategory _category = null!;
    private FinancialAccount _otherAccount = null!;
    private FinancialCategory _otherCategory = null!;

    public async Task InitializeAsync()
    {
        _cs = await postgres.CreateDatabaseAsync();
        await using var db = Db();
        _user = await new UserDirectory(db, TimeProvider.System).ResolveAsync("https://auth.test.invalid", "a", "A", CancellationToken.None);
        _ws = FinancialWorkspace.CreatePersonal(_user, Now);
        var user2 = await new UserDirectory(db, TimeProvider.System).ResolveAsync("https://auth.test.invalid", "b", "B", CancellationToken.None);
        _other = FinancialWorkspace.CreatePersonal(user2, Now);
        var repo = new FinancialWorkspaceRepository(db);
        await repo.AddAsync(_ws, default); await repo.AddAsync(_other, default);
        _account = Account(_ws); _otherAccount = Account(_other);
        _category = FinancialCategory.Create(_ws.Id, "Moradia", CategoryType.Expense, _user, Now);
        _otherCategory = FinancialCategory.Create(_other.Id, "Moradia", CategoryType.Expense, user2, Now);
        db.AddRange(_account, _otherAccount, _category, _otherCategory);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task FutureRecurrence_AppearsWithoutMaterialization_AndNothingIsWrittenOnRead()
    {
        var recurrence = await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        await using var db = Db();

        var snapshot = await new FinancialCalendarRepository(db).ListAsync(_ws.Id, Filter(), default);

        var item = Assert.Single(snapshot.Items, i => i.Source == FinancialCalendarSource.RecurrenceOccurrence);
        Assert.Equal((200m, FinancialCalendarStatus.Pending, "Planned", recurrence.Id), (item.Amount, item.Status, item.ReconciliationStatus, item.RecurrenceId));
        Assert.Equal(200m, snapshot.Summary.PendingExpense);
        Assert.Equal(0, await db.FinancialRecurrenceMaterializations.CountAsync());
        Assert.Equal(0, await db.FinancialPlannedTransactions.CountAsync());
    }

    [Fact]
    public async Task OctoberOccurrence_IsNeedsReview_NotOverdue_AndNotInProjectedFlow()
    {
        await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        var octoberPlanned = FinancialPlannedTransaction.Create(_ws.Id, Details(300m, new DateOnly(2026, 10, 20), "IPTU"), _user, Now);
        octoberPlanned.MarkHistoricalReview();
        await using (var seed = Db()) { seed.FinancialPlannedTransactions.Add(octoberPlanned); await seed.SaveChangesAsync(); }
        await using var db = Db();

        var snapshot = await new FinancialCalendarRepository(db).ListAsync(_ws.Id, new FinancialCalendarFilter(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), null, null, Today), default);
        var review = snapshot.Items.Where(i => i.Status == FinancialCalendarStatus.NeedsReview).ToList();
        var balance = await new FinancialCalendarBalanceRepository(db).ReadAsync(_ws.Id, null, new DateOnly(2026, 12, 31), Today, default);
        var account = await new FinancialAccountRepository(db).SumPendingPlannedAsync(_ws.Id, _account.Id, Today, new DateOnly(2026, 12, 31), default);

        Assert.Equal(2, review.Count);
        Assert.Equal((0m, 0m), (snapshot.Summary.OverdueExpense, snapshot.Summary.PendingExpense));
        Assert.DoesNotContain(balance!.Pending, p => p.Date < NovFirst);
        Assert.Equal(0m, account.OverdueExpense);
    }

    [Fact]
    public async Task PaymentLinked_ConsolidatesOnce_WithoutResidual_AndFlowNoLongerCountsThePlanned()
    {
        var recurrence = await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10), estimated: true);
        var tx = await AddPluggyTransactionAsync("PIX ALUGUEL JOAO", 184.50m, new DateOnly(2026, 11, 10));
        await LinkAsync(recurrence.Id, NovFirst, null, tx.Id);
        await using var db = Db();

        var snapshot = await new FinancialCalendarRepository(db).ListAsync(_ws.Id, Filter(), default);
        var obligations = await FixedObligationReader.LoadAsync(db, _ws.Id, NovFirst, NovLast, Today, default);

        var paid = Assert.Single(obligations);
        Assert.Equal((ObligationSituation.Realized, 184.50m, 200m), (paid.Situation, paid.Consolidated, paid.PlannedAmount));
        Assert.Equal(184.50m, FixedObligationIndicators.FixasConsolidadas(obligations));
        Assert.Equal(0m, FixedObligationIndicators.FixasPrevistasPendentes(obligations));
        Assert.Equal(0m, snapshot.Summary.PendingExpense); // sem resíduo de 15,50 e sem previsão duplicada
        var only = Assert.Single(snapshot.Items); // a movimentação é o único evento (não cria evento equivalente)
        Assert.Equal((tx.Id, "Reconciled", 184.50m, tx.Id), (only.Id, only.ReconciliationStatus, only.ActualAmount, only.TransactionId));
        Assert.Equal(184.50m, snapshot.Summary.RealizedExpense); // contado uma única vez
    }

    [Fact]
    public async Task UnlinkedPluggyPayment_RemainsAnIndependentRealizedExpense()
    {
        await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        var tx = await AddPluggyTransactionAsync("COMPRA MERCADO", 80m, new DateOnly(2026, 11, 5));
        await using var db = Db();

        var snapshot = await new FinancialCalendarRepository(db).ListAsync(_ws.Id, Filter(), default);

        Assert.Equal(80m, snapshot.Summary.RealizedExpense);
        Assert.Null(snapshot.Items.Single(i => i.Id == tx.Id).ReconciliationStatus);
        Assert.Equal(200m, snapshot.Summary.PendingExpense);
    }

    [Fact]
    public async Task CompetenceException_ReplacesTheRecurrence_NeverSums()
    {
        var recurrence = await AddRecurrenceAsync("Plano", 100m, new DateOnly(2026, 10, 10));
        var exception = FinancialPlannedTransaction.Create(_ws.Id, Details(150m, new DateOnly(2026, 11, 12), "Plano"), _user, Now);
        exception.MarkAsCompetenceException(recurrence.Id, NovFirst);
        await using (var seed = Db()) { seed.FinancialPlannedTransactions.Add(exception); await seed.SaveChangesAsync(); }
        await using var db = Db();

        var snapshot = await new FinancialCalendarRepository(db).ListAsync(_ws.Id, Filter(), default);
        var account = await new FinancialAccountRepository(db).SumPendingPlannedAsync(_ws.Id, _account.Id, Today, NovLast, default);
        var budget = await BudgetFactReader.ReadAsync(db, _ws.Id, NovFirst, NovFirst.AddMonths(1), default, Today);

        Assert.Equal(150m, snapshot.Summary.PendingExpense);
        Assert.Equal(150m, account.PlannedExpense);
        Assert.Equal(150m, budget.Where(f => f.State == BudgetFactState.Pending).Sum(f => f.Amount));
        Assert.DoesNotContain(snapshot.Items, i => i.Source == FinancialCalendarSource.RecurrenceOccurrence);
    }

    [Fact]
    public async Task MaterializedOccurrence_SuppressesTheVirtualOne()
    {
        var recurrence = await AddRecurrenceAsync("Plano", 100m, new DateOnly(2026, 11, 10), until: new DateOnly(2026, 11, 30));
        await using (var seed = Db())
        {
            var planned = FinancialPlannedTransaction.Create(_ws.Id, Details(100m, new DateOnly(2026, 11, 10), "Plano"), _user, Now);
            seed.FinancialPlannedTransactions.Add(planned);
            seed.FinancialRecurrenceMaterializations.Add(FinancialRecurrenceMaterialization.Create(_ws.Id, recurrence.Id, 1, new DateOnly(2026, 11, 10), planned.Id, Now));
            await seed.SaveChangesAsync();
        }
        await using var db = Db();

        var snapshot = await new FinancialCalendarRepository(db).ListAsync(_ws.Id, Filter(), default);

        Assert.Equal(100m, snapshot.Summary.PendingExpense);
        Assert.Single(snapshot.Items);
    }

    [Fact]
    public async Task AllConsumers_AgreeOnTheSamePendingFixedExpense()
    {
        await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        var paid = await AddRecurrenceAsync("Internet", 100m, new DateOnly(2026, 10, 15));
        var tx = await AddPluggyTransactionAsync("INTERNET FIBRA", 100m, new DateOnly(2026, 11, 15));
        await LinkAsync(paid.Id, NovFirst, null, tx.Id);
        await using var db = Db();

        var agenda = (await new FinancialCalendarRepository(db).ListAsync(_ws.Id, Filter(), default)).Summary.PendingExpense;
        var account = (await new FinancialAccountRepository(db).SumPendingPlannedAsync(_ws.Id, _account.Id, Today, NovLast, default)).PlannedExpense;
        var budget = (await BudgetFactReader.ReadAsync(db, _ws.Id, NovFirst, NovFirst.AddMonths(1), default, Today)).Where(f => f.State == BudgetFactState.Pending).Sum(f => f.Amount);
        var projection = (await new FinancialCalendarBalanceRepository(db).ReadAsync(_ws.Id, null, NovLast, Today, default))!.Pending.Sum(p => p.Expense);

        Assert.Equal([200m, 200m, 200m, 200m], new[] { agenda, account, budget, projection });
    }

    [Fact]
    public async Task CalendarRead_EndingBeforeTheCurrentMonth_DoesNotFailOnVirtualRecurrences()
    {
        await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        await using var db = Db();

        // Painel do mês: compromissos em aberto "até o fim do mês anterior" com hoje já em novembro (início da janela virtual > fim).
        var snapshot = await new FinancialCalendarBalanceRepository(db).ReadAsync(_ws.Id, null, NovFirst.AddDays(-1), Today, default);

        Assert.NotNull(snapshot);
        Assert.Empty(await FixedObligationReader.LoadVirtualPendingAsync(db, _ws.Id, NovFirst, NovFirst.AddDays(-1), Today, default));
    }

    [Fact]
    public async Task Reconciler_LinksOnlyUniqueMatch_IsIdempotent_AndNeverMovesAConfirmedLink()
    {
        var recurrence = await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10), estimated: true);
        var first = await AddPluggyTransactionAsync("PIX ALUGUEL JOAO", 184.50m, new DateOnly(2026, 11, 9));
        await using (var db = Db()) Assert.Equal(1, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, Today, Now, default));
        await using (var db = Db()) Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, Today, Now, default)); // reprocessamento idempotente
        var second = await AddPluggyTransactionAsync("PIX ALUGUEL JOAO", 190m, new DateOnly(2026, 11, 11));
        await using (var db = Db()) Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, Today, Now, default)); // não troca o vínculo confirmado

        await using var verify = Db();
        var settlement = Assert.Single(await verify.FinancialObligationSettlements.ToListAsync());
        Assert.Equal((first.Id, recurrence.Id, NovFirst, SettlementOrigin.Auto), (settlement.FinancialTransactionId, settlement.RecurrenceId, settlement.Competence, settlement.Origin));
        Assert.NotEqual(second.Id, settlement.FinancialTransactionId);
    }

    [Fact]
    public async Task Reconciler_UsesAlreadyImportedVivoDebitAcrossCompetences_WithoutDuplicateExpense()
    {
        const string description = "Débito automático DA VIVO-RS 11186219";
        var recurrence = await AddRecurrenceAsync("Vivo", 380m, new DateOnly(2026, 11, 10));
        var novPayment = await AddPluggyTransactionAsync(description, 361m, new DateOnly(2026, 11, 17), uncategorized: true);
        var novemberRun = new DateOnly(2026, 11, 30);
        await using (var db = Db())
            Assert.Equal(1, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, novemberRun, Now, default));

        var decPayment = await AddPluggyTransactionAsync(description, 400m, new DateOnly(2026, 12, 24), uncategorized: true);
        var decemberRun = new DateOnly(2026, 12, 25);
        await using (var db = Db())
            Assert.Equal(1, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, decemberRun, Now, default));
        await using var verify = Db();
        Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(verify, _ws.Id, decemberRun, Now, default));

        var decemberEnd = new DateOnly(2026, 12, 31);
        var amounts = await FixedObligationReader.LoadAsync(verify, _ws.Id, NovFirst, decemberEnd, decemberRun, default);
        Assert.Collection(amounts,
            nov => Assert.Equal((recurrence.Id, ObligationSituation.Realized, 380m, 361m, novPayment.Id), (nov.RecurrenceId!.Value, nov.Situation, nov.PlannedAmount, nov.Consolidated, nov.TransactionId!.Value)),
            dec => Assert.Equal((recurrence.Id, ObligationSituation.Realized, 380m, 400m, decPayment.Id), (dec.RecurrenceId!.Value, dec.Situation, dec.PlannedAmount, dec.Consolidated, dec.TransactionId!.Value)));
        Assert.Equal(0m, FixedObligationIndicators.FixasPrevistasPendentes(amounts));

        var budget = await BudgetFactReader.ReadAsync(verify, _ws.Id, NovFirst, decemberEnd.AddDays(1), default, decemberRun);
        Assert.DoesNotContain(budget, fact => fact.State == BudgetFactState.Pending);
        Assert.Equal(761m, budget.Where(fact => fact.State == BudgetFactState.Realized).Sum(fact => fact.Amount));

        var snapshot = await new FinancialCalendarRepository(verify).ListAsync(_ws.Id, new(NovFirst, decemberEnd, null, null, decemberRun), default);
        Assert.Equal((0m, 0m, 761m), (snapshot.Summary.PendingExpense, snapshot.Summary.OverdueExpense, snapshot.Summary.RealizedExpense));
        var projection = await new FinancialCalendarBalanceRepository(verify).ReadAsync(_ws.Id, null, decemberEnd, decemberRun, default);
        Assert.Equal(0m, projection!.Pending.Sum(day => day.Expense));
        var transactions = await verify.FinancialTransactions.ToListAsync();
        Assert.Equal(2, transactions.Count);
        Assert.All(transactions, t => Assert.Equal(_category.Id, t.CategoryId));
    }

    [Fact]
    public async Task Reconciler_CompetenceSuffixDescription_Links_AndLeavesThePluggyTransactionUntouched()
    {
        await AddRecurrenceAsync("DMAE — novembro/2026", 150m, new DateOnly(2026, 10, 10), estimated: true);
        var payment = await AddPluggyTransactionAsync("PAGTO DMAE PORTO ALEGRE", 168.30m, new DateOnly(2026, 11, 9));
        async Task<string> Snapshot() { await using var d = Db(); var t = await d.FinancialTransactions.AsNoTracking().SingleAsync(x => x.Id == payment.Id); return $"{t.Amount}|{t.TransactionDate}|{t.Description}|{t.IsCancelled}|{t.UpdatedAt:O}|{t.PlannedTransactionId}"; }
        var before = await Snapshot();

        await using (var db = Db()) Assert.Equal(1, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, Today, Now, default));

        Assert.Equal(before, await Snapshot());
        await using var verify = Db();
        Assert.Equal(payment.Id, Assert.Single(await verify.FinancialObligationSettlements.ToListAsync()).FinancialTransactionId);
    }

    [Fact]
    public async Task Reconciler_AmbiguousOrPartialOrOtherOrigin_StaysForReview()
    {
        await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        await AddPluggyTransactionAsync("PIX ALUGUEL A", 200m, new DateOnly(2026, 11, 9));
        await AddPluggyTransactionAsync("PIX ALUGUEL B", 200m, new DateOnly(2026, 11, 10)); // ambíguo
        await using var db = Db();

        Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, Today, Now, default));
        Assert.Empty(await db.FinancialObligationSettlements.ToListAsync());
        Assert.Equal(200m, FixedObligationIndicators.FixasPrevistasPendentes(await FixedObligationReader.LoadAsync(db, _ws.Id, NovFirst, NovLast, Today, default)));
    }

    [Fact]
    public async Task Reconciler_PartialPaymentOfFixedAmount_IsNotSettled()
    {
        await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        await AddPluggyTransactionAsync("PIX ALUGUEL JOAO", 100m, new DateOnly(2026, 11, 9));
        await using var db = Db();

        Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, Today, Now, default));
    }

    [Fact]
    public async Task Database_RejectsTwoPaymentsForOneOccurrence_AndOnePaymentForTwoObligations()
    {
        var a = await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        var b = await AddRecurrenceAsync("Internet", 100m, new DateOnly(2026, 10, 15));
        var t1 = await AddPluggyTransactionAsync("ALUGUEL", 200m, new DateOnly(2026, 11, 9));
        var t2 = await AddPluggyTransactionAsync("ALUGUEL 2", 200m, new DateOnly(2026, 11, 9));
        await LinkAsync(a.Id, NovFirst, null, t1.Id);

        var twoPayments = await Assert.ThrowsAsync<DbUpdateException>(() => LinkAsync(a.Id, NovFirst, null, t2.Id));
        var twoObligations = await Assert.ThrowsAsync<DbUpdateException>(() => LinkAsync(b.Id, NovFirst, null, t1.Id));

        Assert.Equal("ux_obligation_settlement_recurrence_competence", ((PostgresException)twoPayments.InnerException!).ConstraintName);
        Assert.Equal("ux_obligation_settlement_transaction", ((PostgresException)twoObligations.InnerException!).ConstraintName);
    }

    [Fact]
    public async Task Workspaces_AreIsolated()
    {
        await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10));
        await using var db = Db();

        var other = await FixedObligationReader.LoadAsync(db, _other.Id, NovFirst, NovLast, Today, default);
        var mine = await FixedObligationReader.LoadAsync(db, _ws.Id, NovFirst, NovLast, Today, default);

        Assert.Empty(other);
        Assert.Single(mine);
        await using var cross = Db();
        // O vínculo entre workspaces diferentes é impossível: a FK composta exige a mesma família.
        var tx = await AddPluggyTransactionAsync("ALUGUEL", 200m, new DateOnly(2026, 11, 9));
        var foreignRecurrence = await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10), workspace: _other, account: _otherAccount, category: _otherCategory);
        await Assert.ThrowsAsync<DbUpdateException>(() => LinkAsync(foreignRecurrence.Id, NovFirst, null, tx.Id));
    }

    [Fact]
    public async Task Reconciler_LinksPlainInstallment_WhenTheSameSeriesWasAlreadySettledByThatBankDebit()
    {
        const string bank = "Débito automático DA PM P ALEGR 02584";
        var first = await AddPlannedAsync("IPTU Casa Salso — parcela 1/3", 319.30m, new DateOnly(2026, 10, 8));
        var second = await AddPlannedAsync("IPTU Casa Salso — parcela 2/3 (estimada)", 319.35m, new DateOnly(2026, 11, 8));
        var octDebit = await AddPluggyTransactionAsync(bank, 319.30m, new DateOnly(2026, 10, 9));
        var novDebit = await AddPluggyTransactionAsync(bank, 319.30m, new DateOnly(2026, 11, 10));
        var run = new DateOnly(2026, 11, 20);

        // Sem parcela conciliada da série, a previsão avulsa não é quitada por descrição e valor parecidos.
        await using (var db = Db()) Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, run, Now, default));

        await LinkPlannedAsync(first.Id, new DateOnly(2026, 10, 1), octDebit.Id);
        await using (var db = Db()) Assert.Equal(1, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, run, Now, default));
        await using (var db = Db()) Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, run, Now, default)); // idempotente

        await using var verify = Db();
        var settlement = await verify.FinancialObligationSettlements.AsNoTracking().SingleAsync(s => s.PlannedTransactionId == second.Id);
        Assert.Equal((novDebit.Id, (Guid?)null, NovFirst, SettlementOrigin.Auto), (settlement.FinancialTransactionId, settlement.RecurrenceId, settlement.Competence, settlement.Origin));
        Assert.False(await verify.PendingPlanned(_ws.Id).AnyAsync(p => p.Id == second.Id)); // sai das pendências da Agenda e da projeção
        Assert.Equal(2, await verify.FinancialTransactions.CountAsync()); // nenhuma despesa nova
    }

    [Fact]
    public async Task Reconciler_DoesNotRelinkAPairTheUserUnlinked()
    {
        const string bank = "Débito automático DA PM P ALEGR 02584";
        var first = await AddPlannedAsync("IPTU Casa Salso — parcela 1/3", 319.30m, new DateOnly(2026, 10, 8));
        var second = await AddPlannedAsync("IPTU Casa Salso — parcela 2/3 (estimada)", 319.35m, new DateOnly(2026, 11, 8));
        var octDebit = await AddPluggyTransactionAsync(bank, 319.30m, new DateOnly(2026, 10, 9));
        await AddPluggyTransactionAsync(bank, 319.30m, new DateOnly(2026, 11, 10));
        await LinkPlannedAsync(first.Id, new DateOnly(2026, 10, 1), octDebit.Id);
        var run = new DateOnly(2026, 11, 20);
        await using (var db = Db()) Assert.Equal(1, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, run, Now, default));

        await using (var db = Db())
        {
            (await db.FinancialObligationSettlements.SingleAsync(s => s.PlannedTransactionId == second.Id && s.RemovedAt == null)).Remove(Now);
            await db.SaveChangesAsync();
        }

        await using (var db = Db()) Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, run, Now, default));
        await using var verify = Db();
        Assert.True(await verify.PendingPlanned(_ws.Id).AnyAsync(p => p.Id == second.Id)); // continua pendente até nova decisão do usuário
    }

    [Fact]
    public async Task Reconciler_LeavesPlainInstallmentPending_WhenTwoDebitsCouldSettleIt()
    {
        const string bank = "Débito automático DA PM P ALEGR 02584";
        var first = await AddPlannedAsync("IPTU Casa Salso — parcela 1/3", 319.30m, new DateOnly(2026, 10, 8));
        var second = await AddPlannedAsync("IPTU Casa Salso — parcela 2/3 (estimada)", 319.35m, new DateOnly(2026, 11, 8));
        var octDebit = await AddPluggyTransactionAsync(bank, 319.30m, new DateOnly(2026, 10, 9));
        await AddPluggyTransactionAsync(bank, 319.30m, new DateOnly(2026, 11, 10));
        await AddPluggyTransactionAsync(bank, 319.31m, new DateOnly(2026, 11, 12));
        await LinkPlannedAsync(first.Id, new DateOnly(2026, 10, 1), octDebit.Id);

        await using (var db = Db()) Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, new DateOnly(2026, 11, 20), Now, default));
        await using var verify = Db();
        Assert.True(await verify.PendingPlanned(_ws.Id).AnyAsync(p => p.Id == second.Id));
    }

    [Fact]
    public async Task LinkingDoesNotChangeTheBankTransactionOrTheRealizedBalance()
    {
        var recurrence = await AddRecurrenceAsync("Aluguel", 200m, new DateOnly(2026, 10, 10), estimated: true);
        var tx = await AddPluggyTransactionAsync("PIX ALUGUEL JOAO", 184.50m, new DateOnly(2026, 11, 9));
        await using var before = Db();
        var realizedBefore = (await new FinancialCalendarRepository(before).ListAsync(_ws.Id, Filter(), default)).Summary.RealizedExpense;
        await LinkAsync(recurrence.Id, NovFirst, null, tx.Id);

        await using var after = Db();
        var persisted = await after.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == tx.Id);
        var realizedAfter = (await new FinancialCalendarRepository(after).ListAsync(_ws.Id, Filter(), default)).Summary.RealizedExpense;

        Assert.Equal((184.50m, new DateOnly(2026, 11, 9), FinancialTransactionOrigin.PluggyImport, false), (persisted.Amount, persisted.TransactionDate, persisted.Origin, persisted.IsCancelled));
        Assert.Equal(realizedBefore, realizedAfter);
    }

    [Fact]
    public async Task ReviewSettlement_PaysAClosedCompetenceWithTheChosenDebit_WithoutTouchingIt_AndCanBeUndone()
    {
        // Pago com atraso, juros e descrição do banco diferente: o conciliador não acha par seguro e novembro fica "a revisar".
        var december = new DateOnly(2026, 12, 11);
        var recurrence = await AddRecurrenceAsync("PRONAMPE", 1900m, new DateOnly(2026, 10, 10));
        var paid = await AddPluggyTransactionAsync("Pagamento efetuado|ITAUBANCO", 1906.44m, new DateOnly(2026, 11, 23));
        var tax = await AddPluggyTransactionAsync("Transferência enviada pelo Pix|MINISTERIO DA FAZENDA", 1990.31m, new DateOnly(2026, 11, 19));
        await AddPluggyTransactionAsync("Mercado", 500m, new DateOnly(2026, 11, 15));
        await using (var db = Db()) Assert.Equal(0, await FixedObligationReconciler.ReconcileAsync(db, _ws.Id, december, Now, default));
        Assert.Equal(ObligationSituation.NeedsReview, (await NovemberAsync(recurrence, december)).Situation);

        // Só débitos da conta, na janela de vencimento e a até 10% do valor: a compra de R$ 500,00 não é candidata.
        await using (var db = Db())
            Assert.Equal([tax.Id, paid.Id], (await ReviewSettlementWriter.CandidatesAsync(db, await db.FinancialRecurrences.SingleAsync(r => r.Id == recurrence.Id), NovFirst, december, default)).Select(c => c.TransactionId).ToList());

        Assert.Equal(ReviewSettlementStatus.Ok, (await SettleReviewAsync(recurrence, NovFirst, paid.Id, december)).Status);

        var settled = await NovemberAsync(recurrence, december);
        Assert.Equal((ObligationSituation.Realized, paid.Id, 1906.44m), (settled.Situation, settled.TransactionId, settled.ActualAmount));
        await using (var db = Db())
        {
            var persisted = await db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == paid.Id);
            Assert.Equal((1906.44m, new DateOnly(2026, 11, 23), false, (Guid?)null), (persisted.Amount, persisted.TransactionDate, persisted.IsCancelled, persisted.PlannedTransactionId));
            Assert.Equal(SettlementOrigin.Manual, (await db.FinancialObligationSettlements.SingleAsync(s => s.RecurrenceId == recurrence.Id && s.RemovedAt == null)).Origin);
            Assert.Equal(1900m, (await db.FinancialRecurrences.SingleAsync(r => r.Id == recurrence.Id)).Amount);
            // Na Agenda, a competência aparece como o lançamento do banco, com a recorrência e a competência que ele quita (para oferecer o desfazer).
            var item = (await new FinancialCalendarRepository(db).ListAsync(_ws.Id, new FinancialCalendarFilter(NovFirst, NovLast, null, null, december), default)).Items.Single(i => i.Id == paid.Id);
            Assert.Equal(("Reconciled", (Guid?)recurrence.Id, (DateOnly?)NovFirst), (item.ReconciliationStatus, item.SettledRecurrenceId, item.SettledCompetence));
        }
        // Uma competência, um pagamento.
        Assert.Equal((ReviewSettlementStatus.Conflict, ReviewSettlementRule.AlreadySettled), Pair(await SettleReviewAsync(recurrence, NovFirst, tax.Id, december)));

        Assert.Equal(ReviewSettlementStatus.Ok, (await UnsettleReviewAsync(recurrence, NovFirst, december)).Status);
        Assert.Equal(ObligationSituation.NeedsReview, (await NovemberAsync(recurrence, december)).Situation);
        Assert.Equal((ReviewSettlementStatus.Conflict, ReviewSettlementRule.NotSettled), Pair(await UnsettleReviewAsync(recurrence, NovFirst, december)));
    }

    [Fact]
    public async Task ReviewSettlement_RefusesTheOpenMonth_AnIncompatibleDebit_AndACompetenceWithItsOwnPlanned()
    {
        var december = new DateOnly(2026, 12, 11);
        var recurrence = await AddRecurrenceAsync("PRONAMPE", 1900m, new DateOnly(2026, 10, 10));
        var paid = await AddPluggyTransactionAsync("Pagamento efetuado|ITAUBANCO", 1906.44m, new DateOnly(2026, 12, 10));
        var unrelated = await AddPluggyTransactionAsync("Mercado", 500m, new DateOnly(2026, 11, 15));
        var october = new DateOnly(2026, 10, 1);
        await using (var db = Db())
        {
            var exception = FinancialPlannedTransaction.Create(_ws.Id, Details(1900m, new DateOnly(2026, 10, 10), "PRONAMPE"), _user, Now);
            exception.MarkAsCompetenceException(recurrence.Id, october);
            db.FinancialPlannedTransactions.Add(exception);
            await db.SaveChangesAsync();
        }

        // Mês corrente: segue o fluxo normal (vínculo bancário/confirmação), nunca a quitação de histórico.
        Assert.Equal((ReviewSettlementStatus.Invalid, ReviewSettlementRule.OpenCompetence), Pair(await SettleReviewAsync(recurrence, new DateOnly(2026, 12, 1), paid.Id, december)));
        Assert.Equal((ReviewSettlementStatus.Invalid, ReviewSettlementRule.NotCandidate), Pair(await SettleReviewAsync(recurrence, NovFirst, unrelated.Id, december)));
        Assert.Equal((ReviewSettlementStatus.Conflict, ReviewSettlementRule.HasPlanned), Pair(await SettleReviewAsync(recurrence, october, paid.Id, december)));
        await using var verify = Db();
        Assert.False(await verify.FinancialObligationSettlements.AnyAsync(s => s.WorkspaceId == _ws.Id));
    }

    [Fact]
    public async Task ReviewSettlement_OffersDebitsFromTheWorkspacesOtherAccounts_SoAMonthPaidByThePreviousAccountCanBeSettled()
    {
        // A recorrência foi movida para a conta atual depois de novembro, pago pela conta anterior (encerrada) com outra descrição.
        var december = new DateOnly(2026, 12, 11);
        var recurrence = await AddRecurrenceAsync("PRONAMPE", 1900m, new DateOnly(2026, 10, 10));
        var previous = Account(_ws);
        await using (var db = Db()) { db.FinancialAccounts.Add(previous); await db.SaveChangesAsync(); }
        var fromPrevious = await AddPluggyTransactionAsync("PARCELA GIRO 05/48", 1886.22m, new DateOnly(2026, 11, 21), account: previous);
        var fromCurrent = await AddPluggyTransactionAsync("Pagamento efetuado|ITAUBANCO", 1906.44m, new DateOnly(2026, 11, 2));
        var otherFamily = FinancialTransaction.CreateFromPluggy(_other.Id, _otherAccount.Id, _otherCategory.Id, CategoryType.Expense, "PARCELA GIRO", 1900m, new DateOnly(2026, 11, 10), _user, Now);
        await using (var db = Db()) { db.FinancialTransactions.Add(otherFamily); await db.SaveChangesAsync(); }

        await using (var db = Db())
        {
            var candidates = await ReviewSettlementWriter.CandidatesAsync(db, await db.FinancialRecurrences.SingleAsync(r => r.Id == recurrence.Id), NovFirst, december, default);
            // A conta da despesa vem primeiro, mesmo mais longe do vencimento; outro orçamento nunca aparece.
            Assert.Equal([(fromCurrent.Id, _account.Name), (fromPrevious.Id, previous.Name)], candidates.Select(c => (c.TransactionId, c.AccountName)).ToList());
        }

        Assert.Equal(ReviewSettlementStatus.Ok, (await SettleReviewAsync(recurrence, NovFirst, fromPrevious.Id, december)).Status);
        var settled = await NovemberAsync(recurrence, december);
        Assert.Equal((ObligationSituation.Realized, fromPrevious.Id, 1886.22m), (settled.Situation, settled.TransactionId, settled.ActualAmount));
        Assert.Equal((ReviewSettlementStatus.Invalid, ReviewSettlementRule.NotCandidate), Pair(await SettleReviewAsync(recurrence, new DateOnly(2026, 10, 1), otherFamily.Id, december)));
    }

    private async Task<FixedObligation> NovemberAsync(FinancialRecurrence recurrence, DateOnly today)
    {
        await using var db = Db();
        return (await FixedObligationReader.LoadAsync(db, _ws.Id, NovFirst, NovLast, today, default)).Single(o => o.RecurrenceId == recurrence.Id);
    }

    private async Task<ReviewSettlementOutcome> SettleReviewAsync(FinancialRecurrence recurrence, DateOnly competence, Guid transactionId, DateOnly today)
    {
        await using var db = Db();
        return await ReviewSettlementWriter.SettleAsync(db, await db.FinancialRecurrences.SingleAsync(r => r.Id == recurrence.Id), competence, transactionId, today, Now, default);
    }

    private async Task<ReviewSettlementOutcome> UnsettleReviewAsync(FinancialRecurrence recurrence, DateOnly competence, DateOnly today)
    {
        await using var db = Db();
        return await ReviewSettlementWriter.UnsettleAsync(db, await db.FinancialRecurrences.SingleAsync(r => r.Id == recurrence.Id), competence, today, Now, default);
    }

    private static (ReviewSettlementStatus, string?) Pair(ReviewSettlementOutcome outcome) => (outcome.Status, outcome.Message);

    // ----- apoio -----
    private static FinancialCalendarFilter Filter() => new(NovFirst, NovLast, null, null, Today);
    private Saldo360DbContext Db() => PostgresFixture.CreateDbContext(_cs);

    private FinancialAccount Account(FinancialWorkspace ws) => FinancialAccount.Create(ws.Id,
        AccountDetails.TryCreate("Itaú", null, nameof(AccountType.Checking), nameof(FinancialScope.PF), null, 1000m, new DateOnly(2026, 9, 1), out _)!, ws.OwnerUserId, Now);

    private PlannedTransactionDetails Details(decimal amount, DateOnly due, string description) =>
        PlannedTransactionDetails.TryCreate(_account.Id, _category.Id, "Expense", description, amount, due, out _)!;

    private async Task<FinancialRecurrence> AddRecurrenceAsync(string description, decimal amount, DateOnly start, bool estimated = false, DateOnly? until = null,
        FinancialWorkspace? workspace = null, FinancialAccount? account = null, FinancialCategory? category = null)
    {
        var recurrence = FinancialRecurrence.Create((workspace ?? _ws).Id, new RecurrenceDetails((account ?? _account).Id, (category ?? _category).Id, CategoryType.Expense, description, amount,
            estimated, RecurrenceFrequency.Monthly, 1, start, until, null, start.Day, null, ExpenseNature.Fixed), Now);
        await using var db = Db(); db.FinancialRecurrences.Add(recurrence); await db.SaveChangesAsync();
        return recurrence;
    }

    private async Task<FinancialTransaction> AddPluggyTransactionAsync(string description, decimal amount, DateOnly date, bool uncategorized = false, FinancialAccount? account = null)
    {
        var tx = FinancialTransaction.CreateFromPluggy(_ws.Id, (account ?? _account).Id, uncategorized ? null : _category.Id, CategoryType.Expense, description, amount, date, _user, Now);
        await using var db = Db(); db.FinancialTransactions.Add(tx); await db.SaveChangesAsync();
        return tx;
    }

    private async Task<FinancialPlannedTransaction> AddPlannedAsync(string description, decimal amount, DateOnly due)
    {
        var planned = FinancialPlannedTransaction.Create(_ws.Id, Details(amount, due, description), _user, Now);
        await using var db = Db(); db.FinancialPlannedTransactions.Add(planned); await db.SaveChangesAsync();
        return planned;
    }

    private async Task LinkPlannedAsync(Guid plannedId, DateOnly competence, Guid transactionId)
    {
        await using var db = Db();
        db.FinancialObligationSettlements.Add(FinancialObligationSettlement.Create(_ws.Id, null, competence, plannedId, transactionId, SettlementOrigin.Manual, Now));
        await db.SaveChangesAsync();
    }

    private async Task LinkAsync(Guid recurrenceId, DateOnly competence, Guid? plannedId, Guid transactionId)
    {
        await using var db = Db();
        db.FinancialObligationSettlements.Add(FinancialObligationSettlement.Create(
            db.FinancialRecurrences.AsNoTracking().Where(r => r.Id == recurrenceId).Select(r => r.WorkspaceId).Single(), recurrenceId, competence, plannedId, transactionId, SettlementOrigin.Manual, Now));
        await db.SaveChangesAsync();
    }
}

/// <summary>Migration aditiva AddFixedObligationConsolidation: não perde dados existentes, cria só o que é novo e é reversível.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Recurrences")]
[Trait("Dependency", "PostgreSQL")]
public sealed class FixedObligationMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261101180947_AddPluggyDetectedCardRecurrences";

    [Fact]
    public async Task Migration_IsAdditive_PreservesExistingPlannedRows_AndRoundTrips()
    {
        var cs = await postgres.CreateDatabaseAsync();
        Guid plannedId;
        await using (var db = PostgresFixture.CreateDbContext(cs))
        {
            var user = await new UserDirectory(db, TimeProvider.System).ResolveAsync("https://auth.test.invalid", "m", "M", default);
            var ws = FinancialWorkspace.CreatePersonal(user, DateTimeOffset.UtcNow);
            await new FinancialWorkspaceRepository(db).AddAsync(ws, default);
            var account = FinancialAccount.Create(ws.Id, AccountDetails.TryCreate("Itaú", null, nameof(AccountType.Checking), nameof(FinancialScope.PF), null, 10m, new DateOnly(2026, 9, 1), out _)!, user, DateTimeOffset.UtcNow);
            var category = FinancialCategory.Create(ws.Id, "Moradia", CategoryType.Expense, user, DateTimeOffset.UtcNow);
            db.AddRange(account, category); await db.SaveChangesAsync();
            var planned = FinancialPlannedTransaction.Create(ws.Id, PlannedTransactionDetails.TryCreate(account.Id, category.Id, "Expense", "Aluguel", 200m, new DateOnly(2026, 11, 10), out _)!, user, DateTimeOffset.UtcNow);
            db.FinancialPlannedTransactions.Add(planned); await db.SaveChangesAsync(); plannedId = planned.Id;

            var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            await migrator.MigrateAsync(Previous); // desfaz só esta migration
            Assert.False(await ColumnExists(db, "financial_planned_transactions", "exception_recurrence_id"));
            Assert.False(await TableExists(db, "financial_obligation_settlements"));
            Assert.Equal(1, await db.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM financial_planned_transactions WHERE id = {plannedId}").SingleAsync());
            await migrator.MigrateAsync(); // reaplica até a última (o modelo atual exige as migrations posteriores)
        }
        await using var verify = PostgresFixture.CreateDbContext(cs);
        var kept = await verify.FinancialPlannedTransactions.AsNoTracking().SingleAsync(p => p.Id == plannedId);
        Assert.Equal((200m, null, null, false), (kept.Amount, kept.ExceptionRecurrenceId, kept.ExceptionCompetence, kept.NeedsHistoricalReview));
        Assert.True(await TableExists(verify, "financial_obligation_settlements"));
        Assert.True(await ColumnExists(verify, "financial_planned_transactions", "needs_historical_review"));
    }

    private static async Task<bool> TableExists(Saldo360DbContext db, string table) =>
        await db.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM information_schema.tables WHERE table_name = {table}").SingleAsync() == 1;

    private static async Task<bool> ColumnExists(Saldo360DbContext db, string table, string column) =>
        await db.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM information_schema.columns WHERE table_name = {table} AND column_name = {column}").SingleAsync() == 1;
}
