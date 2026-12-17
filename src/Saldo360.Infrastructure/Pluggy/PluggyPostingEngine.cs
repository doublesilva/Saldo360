using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Accounts;
using Saldo360.Application.Classification;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Pluggy;
using Saldo360.Application.Recurrences;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Categories;
using Saldo360.Domain.CreditCards;
using Saldo360.Domain.Pluggy;
using Saldo360.Domain.Transactions;
using Saldo360.Domain.Transfers;
using Saldo360.Infrastructure.CreditCards;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Domain.Common;

namespace Saldo360.Infrastructure.Pluggy;

/// <summary>
/// Transforma as transações importadas (T09.2) em movimentos do núcleo financeiro, sem criar um segundo núcleo: receitas/despesas viram
/// <see cref="FinancialTransaction"/>, transferências entre contas integradas viram <see cref="FinancialTransfer"/>, compras de cartão
/// viram compras de uma parcela na fatura do cartão e o pagamento de fatura vira o pagamento de fatura já existente. Cada transação
/// importada tem no máximo um <see cref="PluggyPosting"/>, que guarda o que ela gerou: reprocessar é idempotente. Roda serializado por
/// orçamento (trava na linha do orçamento) e numa única transação do banco. As regras de decisão ficam em
/// <see cref="PluggyFinancialMapper"/> e <see cref="PluggyPairing"/> (puras).
/// </summary>
internal sealed class PluggyPostingEngine(Saldo360DbContext db, AutomaticDebitSettlementOptions automaticDebitOptions, PluggyOptions pluggyOptions, TimeProvider clock) : IPluggyPostingEngine
{
    /// <summary>
    /// Sem identificador Pix de ponta a ponta, o pareamento automático exige o mesmo dia bancário.
    /// </summary>
    private const int TransferToleranceDays = 0;
    private const int TransferDateMismatchDays = PluggyTransferEligibility.MaxConfirmableDateDistanceDays;
    private const string PixReferenceRuleVersion = "pix-e2e-v1";
    private const int BillPaymentToleranceDays = 3;
    private const int BillEvidenceToleranceDays = 2;
    private const string FallbackCategoryName = "Outros";

    public async Task<PluggyApplySummary> ApplyAsync(Guid workspaceId, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var ownsTransaction = db.Database.CurrentTransaction is null;
        var tx = ownsTransaction ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM financial_workspaces WHERE id = {workspaceId} FOR UPDATE", ct);
            var summary = await new Run(db, workspaceId, userId, now, null, automaticDebitOptions, pluggyOptions).ExecuteAsync(ct);
            await PluggyRecurringChargeDetectionService.ApplyAsync(db, workspaceId, now, ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return summary;
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
        finally
        {
            if (tx is not null) await tx.DisposeAsync();
        }
    }

    public async Task<PluggyRecoveryJob> ExecuteRecoveryJobAsync(Guid workspaceId, Guid userId, Guid jobId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM financial_workspaces WHERE id = {workspaceId} FOR UPDATE", ct);
            if (await GetRecoveryJobAsync(workspaceId, jobId, ct) is { } completed)
                return completed;

            var started = CheckpointTime();
            var summary = await ApplyAsync(workspaceId, userId, started, ct);
            var finished = CheckpointTime();
            db.PluggyRecoveryCheckpoints.Add(new(workspaceId, jobId, userId, started, finished, JsonSerializer.Serialize(summary)));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(jobId, started, finished, summary);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    // PostgreSQL armazena o timestamp em microssegundos. A primeira resposta e a repetição usam a mesma precisão.
    private DateTimeOffset CheckpointTime()
    {
        var utc = clock.GetUtcNow().UtcTicks;
        return new DateTimeOffset(utc - utc % 10, TimeSpan.Zero);
    }

    public async Task<PluggyRecoveryJob?> GetRecoveryJobAsync(Guid workspaceId, Guid jobId, CancellationToken ct)
    {
        var checkpoint = await db.PluggyRecoveryCheckpoints.AsNoTracking()
            .SingleOrDefaultAsync(row => row.WorkspaceId == workspaceId && row.JobId == jobId, ct);
        return checkpoint is null ? null : new(checkpoint.JobId, checkpoint.StartedAt, checkpoint.CompletedAt,
            JsonSerializer.Deserialize<PluggyApplySummary>(checkpoint.Summary)!);
    }

    public Task<PluggyManualResult> ConfirmTransferAsync(Guid workspaceId, Guid userId, Guid postingId, Guid counterpartPostingId, DateTimeOffset now, CancellationToken ct) =>
        ManualAsync(workspaceId, userId, now, new ManualConfirm(postingId, counterpartPostingId), ct);

    public Task<PluggyManualResult> RejectTransferAsync(Guid workspaceId, Guid userId, Guid postingId, Guid counterpartPostingId, DateTimeOffset now, CancellationToken ct) =>
        ManualAsync(workspaceId, userId, now, new ManualReject(postingId, counterpartPostingId), ct);

    public Task<PluggyManualResult> UndoTransferAsync(Guid workspaceId, Guid userId, Guid postingId, DateTimeOffset now, CancellationToken ct) =>
        ManualAsync(workspaceId, userId, now, new ManualUndo(postingId), ct);

    public Task<PluggyManualResult> ConfirmRefundAsync(Guid workspaceId, Guid userId, Guid postingId, Guid originalTransactionId, DateTimeOffset now, CancellationToken ct) =>
        ManualAsync(workspaceId, userId, now, new ManualRefundConfirm(postingId, originalTransactionId), ct);

    public Task<PluggyManualResult> UndoRefundAsync(Guid workspaceId, Guid userId, Guid postingId, DateTimeOffset now, CancellationToken ct) =>
        ManualAsync(workspaceId, userId, now, new ManualRefundUndo(postingId), ct);

    /// <summary>
    /// Ação manual sobre vínculos: com o orçamento travado, valida de novo e executa a MESMA passada do motor (decide, desfaz, pareia, aplica) com a intenção
    /// do usuário incorporada, então os cenários (nenhuma, uma ou ambas as pontas já contabilizadas) seguem o mesmo caminho da inferência automática.
    /// Resultado inválido ou em conflito desfaz a transação inteira: nada é gravado.
    /// </summary>
    private async Task<PluggyManualResult> ManualAsync(Guid workspaceId, Guid userId, DateTimeOffset now, ManualIntent intent, CancellationToken ct)
    {
        var ownsTransaction = db.Database.CurrentTransaction is null;
        var tx = ownsTransaction ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM financial_workspaces WHERE id = {workspaceId} FOR UPDATE", ct);
            var run = new Run(db, workspaceId, userId, now, intent, automaticDebitOptions, pluggyOptions);
            var summary = await run.ExecuteAsync(ct);
            var result = run.ManualResult ?? new PluggyManualResult(PluggyManualOutcome.NotFound);
            if (result.Outcome is PluggyManualOutcome.NotFound or PluggyManualOutcome.Invalid or PluggyManualOutcome.Conflict)
            {
                if (tx is not null) await tx.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                return result;
            }
            if (tx is not null) await tx.CommitAsync(ct);
            return result with { Summary = summary };
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
        finally
        {
            if (tx is not null) await tx.DisposeAsync();
        }
    }

    public async Task<PluggyRecoveryPreview> PreviewAsync(Guid workspaceId, Guid userId, DateTimeOffset now, PluggyRecoveryFilter filter, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) throw new InvalidOperationException("A prévia precisa da própria transação, que é sempre desfeita.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM financial_workspaces WHERE id = {workspaceId} FOR UPDATE", ct);
            var accounts = await (from link in db.PluggyAccountLinks.AsNoTracking()
                                  join account in db.FinancialAccounts.AsNoTracking() on link.FinancialAccountId equals (Guid?)account.Id
                                  where link.WorkspaceId == workspaceId && account.WorkspaceId == workspaceId && link.Kind == PluggyLinkedAccountKind.Bank
                                  orderby link.LinkedAt, link.Id
                                  select new { link.Id, link.DisplayName, AccountId = account.Id, account.Scope }).ToListAsync(ct);
            var before = await MeasureAsync(workspaceId, accounts.Select(a => (a.Id, a.AccountId)).ToList(), ct);
            var today = BusinessCalendar.Today(now);
            var cardReader = new CardProjectionRepository(db, new FinancialCreditCardRepository(db), new FinancialCreditCardPurchaseRepository(db));
            async Task<Dictionary<(Guid CardId, string Competence), PluggyInvoiceFigures>> CardSnapshotAsync() =>
                (await cardReader.LoadAsync(workspaceId, today, null, ct)).SelectMany(card => CardProjectionEngine.Compute(card, today).Invoices)
                    .GroupBy(i => (i.CardId, i.Competence)).ToDictionary(g => g.Key, g =>
                        new PluggyInvoiceFigures(Format(g.Sum(i => i.Obligation)), Format(g.Sum(i => i.Paid)), Format(g.Sum(i => i.Remaining))));
            var invoicesBefore = await CardSnapshotAsync();
            var snapshots = await db.PluggyPostings.AsNoTracking().Where(p => p.WorkspaceId == workspaceId)
                .Select(p => new PostingSnapshot(p.ImportedTransactionId, p.State, p.Kind, p.Reason, p.AppliedType, p.LinkReviewReason, p.AppliedAmount, p.AppliedDate, p.CounterpartPostingId))
                .ToDictionaryAsync(p => p.ImportedTransactionId, ct);
            var run = new Run(db, workspaceId, userId, now, null, automaticDebitOptions, pluggyOptions);
            var summary = await run.ExecuteAsync(ct);
            var after = await MeasureAsync(workspaceId, accounts.Select(a => (a.Id, a.AccountId)).ToList(), ct);
            var invoicesAfter = await CardSnapshotAsync();
            var zeroInvoice = new PluggyInvoiceFigures("0.00", "0.00", "0.00");
            var invoiceDeltas = invoicesBefore.Keys.Union(invoicesAfter.Keys).OrderBy(key => key.CardId).ThenBy(key => key.Competence, StringComparer.Ordinal)
                .Select(key => new PluggyInvoiceDelta(key.CardId, key.Competence, invoicesBefore.GetValueOrDefault(key, zeroInvoice), invoicesAfter.GetValueOrDefault(key, zeroInvoice)))
                .Where(delta => delta.Before != delta.After).ToList();
            var items = run.BuildPreviewItems(snapshots, filter, out var total, out var willChange, out var needsDecision, out var reasons);
            var deltas = accounts.Select(a => new PluggyAccountDelta(a.Id, a.DisplayName, before[a.Id], after[a.Id])).ToList();
            var scopes = accounts.GroupBy(a => a.Scope).OrderBy(g => g.Key).Select(g => new PluggyScopeDelta(
                g.Key.ToString(), SumFigures(g.Select(a => before[a.Id])), SumFigures(g.Select(a => after[a.Id])))).ToList();
            return new PluggyRecoveryPreview(now, summary, deltas, SumFigures(before.Values), SumFigures(after.Values), items, total, willChange, needsDecision, filter.Offset, reasons, scopes, invoiceDeltas);
        }
        finally
        {
            // A prévia nunca persiste: tudo que o motor fez dentro desta transação é descartado.
            await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
        }
    }

    private sealed record PostingSnapshot(Guid ImportedTransactionId, PluggyPostingState State, PluggyPostingKind Kind, string? Reason, CategoryType? AppliedType, string? LinkReviewReason,
        decimal? AppliedAmount, DateOnly? AppliedDate, Guid? CounterpartPostingId);

    /// <summary>Receitas, despesas e transferências (não canceladas) de cada conta bancária integrada, para comparar antes e depois do motor.</summary>
    private async Task<Dictionary<Guid, PluggyFigures>> MeasureAsync(Guid workspaceId, IReadOnlyList<(Guid LinkId, Guid AccountId)> accounts, CancellationToken ct)
    {
        var accountIds = accounts.Select(a => a.AccountId).ToList();
        // Receita e despesa pela regra única dos indicadores (devolução bancária: nem receita, e abate a despesa).
        var transactions = await Saldo360.Infrastructure.Transactions.FinancialTransactionKpi.Project(
                db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && accountIds.Contains(t.AccountId)), db.FinancialCategories.AsNoTracking())
            .GroupBy(t => t.AccountId).Select(g => new { AccountId = g.Key, Revenue = g.Sum(x => x.Revenue + x.NonRevenue), Net = g.Sum(x => x.NetExpense) }).ToListAsync(ct);
        var transfers = await db.FinancialTransfers.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && (accountIds.Contains(t.SourceAccountId) || accountIds.Contains(t.DestinationAccountId)))
            .Select(t => new { t.SourceAccountId, t.DestinationAccountId, t.Amount }).ToListAsync(ct);
        var result = new Dictionary<Guid, PluggyFigures>();
        foreach (var (linkId, accountId) in accounts)
        {
            var income = transactions.Where(t => t.AccountId == accountId).Sum(t => t.Revenue);
            var expense = transactions.Where(t => t.AccountId == accountId).Sum(t => t.Net);
            var transfersIn = transfers.Where(t => t.DestinationAccountId == accountId).Sum(t => t.Amount);
            var transfersOut = transfers.Where(t => t.SourceAccountId == accountId).Sum(t => t.Amount);
            result[linkId] = Figures(income, expense, transfersIn, transfersOut);
        }
        return result;
    }

    private static PluggyFigures Figures(decimal income, decimal expense, decimal transfersIn, decimal transfersOut) =>
        new(Format(income), Format(expense), Format(transfersIn), Format(transfersOut), Format(income - expense + transfersIn - transfersOut));

    private static PluggyFigures SumFigures(IEnumerable<PluggyFigures> figures)
    {
        decimal Sum(Func<PluggyFigures, string> pick) => figures.Sum(f => decimal.Parse(pick(f), System.Globalization.CultureInfo.InvariantCulture));
        return Figures(Sum(f => f.Income), Sum(f => f.Expense), Sum(f => f.TransfersIn), Sum(f => f.TransfersOut));
    }

    private static string Format(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

    private abstract record ManualIntent;
    private sealed record ManualConfirm(Guid PostingId, Guid CounterpartPostingId) : ManualIntent;
    private sealed record ManualReject(Guid PostingId, Guid CounterpartPostingId) : ManualIntent;
    private sealed record ManualUndo(Guid PostingId) : ManualIntent;
    private sealed record ManualRefundConfirm(Guid PostingId, Guid OriginalTransactionId) : ManualIntent;
    private sealed record ManualRefundUndo(Guid PostingId) : ManualIntent;

    /// <summary>Uma execução do motor: carrega tudo do orçamento, decide, aplica e salva.</summary>
    private sealed class Run(Saldo360DbContext db, Guid workspaceId, Guid userId, DateTimeOffset now, ManualIntent? manual, AutomaticDebitSettlementOptions automaticDebitOptions, PluggyOptions pluggyOptions)
    {
        /// <summary>Resultado da ação manual, quando houve uma (nulo = passada comum do motor).</summary>
        public PluggyManualResult? ManualResult { get; private set; }
        private readonly Dictionary<Guid, PluggyAccountLink> linkOfImported = [];
        private readonly HashSet<(Guid First, Guid Second)> rejected = [];
        private readonly Dictionary<(Guid First, Guid Second), PluggyTransferRejection> rejectionRows = [];
        private readonly HashSet<(Guid Debit, Guid Credit)> forcedTransfers = [];
        private readonly HashSet<Guid> linkFlagged = [];
        private readonly List<FinancialBankRefund> refundLinks = [];
        private FinancialTransaction? refundOriginal;
        private decimal originalRefunded;
        private readonly DateOnly today = BusinessCalendar.Today(now);
        private readonly Dictionary<Guid, PluggyPosting> postings = [];
        private readonly Dictionary<Guid, PluggyAccountLink> links = [];
        private readonly Dictionary<Guid, PluggyImportedTransaction> imported = [];
        private readonly Dictionary<Guid, PluggyMovement> decisions = [];
        private readonly Dictionary<Guid, FinancialTransaction> coreTransactions = [];
        private readonly Dictionary<Guid, FinancialTransfer> coreTransfers = [];
        private readonly Dictionary<Guid, FinancialCreditCardInvoicePayment> corePayments = [];
        private readonly Dictionary<(Guid Card, DateOnly Closing), FinancialCreditCardInvoice> invoices = [];
        private readonly Dictionary<Guid, FinancialCreditCard> cards = [];
        private readonly Dictionary<Guid, Dictionary<string, PluggyCardBill>> bills = [];
        private IReadOnlyList<MappableCategory> categories = [];
        private Guid? fallbackCategoryId;
        private readonly Dictionary<Guid, FinancialCreditCardInvoiceAdjustment> adjustments = [];
        // Identificadores externos já usados por ajustes da Pluggy (inclui os cancelados): o índice único os considera, então um crédito
        // recriado depois de cancelado precisa de um identificador novo.
        private readonly HashSet<(Guid Card, string ExternalId)> usedAdjustmentExternalIds = [];
        private readonly Dictionary<Guid, List<PluggyCardBillPayment>> billPayments = [];
        private readonly Dictionary<Guid, PluggyCardBill> billById = [];
        private readonly Dictionary<Guid, PluggyCardBillPayment> billPaymentById = [];
        private int created, updated, waiting, review, covered, transfersPaired, billsPaired, outOfRange, unchanged;
        private int rehomed, creditsApplied, closuresRecorded, staleInvoicesRemoved, billsEvaluated, anchorsUpdated;

        public async Task<PluggyApplySummary> ExecuteAsync(CancellationToken ct)
        {
            foreach (var link in await db.PluggyAccountLinks.Where(l => l.WorkspaceId == workspaceId).ToListAsync(ct)) links[link.Id] = link;
            if (links.Count == 0)
            {
                if (manual is not null) ManualResult = new(PluggyManualOutcome.NotFound); // orçamento sem contas integradas: não há ponta a vincular
                return new(0, 0, 0, 0, 0, 0, 0, 0, 0);
            }

            var connectionIds = links.Values.Select(l => l.ConnectionId).Distinct().ToList();
            var accountIds = links.Values.Select(l => l.PluggyAccountId).Distinct().ToList();
            var byKey = links.Values.ToDictionary(l => (l.ConnectionId, l.PluggyAccountId));
            var rows = await db.PluggyImportedTransactions.AsNoTracking()
                .Where(t => t.WorkspaceId == workspaceId && connectionIds.Contains(t.ConnectionId) && accountIds.Contains(t.PluggyAccountId)).ToListAsync(ct);
            var linkOf = new Dictionary<Guid, PluggyAccountLink>();
            foreach (var row in rows)
                if (byKey.TryGetValue((row.ConnectionId, row.PluggyAccountId), out var link)) { imported[row.Id] = row; linkOf[row.Id] = link; linkOfImported[row.Id] = link; }

            foreach (var posting in await db.PluggyPostings.Where(p => p.WorkspaceId == workspaceId).ToListAsync(ct)) postings[posting.ImportedTransactionId] = posting;
            foreach (var row in await db.PluggyTransferRejections.Where(r => r.WorkspaceId == workspaceId).ToListAsync(ct))
            {
                rejected.Add((row.FirstPostingId, row.SecondPostingId));
                rejectionRows[(row.FirstPostingId, row.SecondPostingId)] = row;
            }
            categories = await db.FinancialCategories.AsNoTracking().Where(c => c.WorkspaceId == workspaceId).ToMappable(db).ToListAsync(ct);
            await LoadCoreAsync(ct);
            refundLinks.AddRange(await db.FinancialBankRefunds.Where(r => r.WorkspaceId == workspaceId).ToListAsync(ct));
            if (manual is ManualRefundConfirm refundIntent)
            {
                refundOriginal = await db.FinancialTransactions.SingleOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Id == refundIntent.OriginalTransactionId, ct);
                if (refundOriginal is not null)
                    originalRefunded = await (from l in db.FinancialBankRefunds join r in db.FinancialTransactions on l.RefundTransactionId equals r.Id
                                              where l.WorkspaceId == workspaceId && l.OriginalTransactionId == refundOriginal.Id && l.CancelledAt == null && !r.IsCancelled
                                              select (decimal?)l.Amount).SumAsync(ct) ?? 0m;
            }
            var billRows = await db.PluggyCardBills.Where(b => b.WorkspaceId == workspaceId).ToListAsync(ct);
            foreach (var group in billRows.GroupBy(b => b.AccountLinkId)) bills[group.Key] = group.ToDictionary(b => b.PluggyBillId, StringComparer.Ordinal);
            foreach (var bill in billRows) billById[bill.Id] = bill;
            foreach (var payment in await db.PluggyCardBillPayments.AsNoTracking().Where(p => p.WorkspaceId == workspaceId).ToListAsync(ct))
            {
                billPaymentById[payment.Id] = payment;
                if (!billPayments.TryGetValue(payment.BillId, out var list)) billPayments[payment.BillId] = list = [];
                list.Add(payment);
            }

            // 1) Decisão por transação (pura). Transações sem posting ainda ganham um, exceto as fora do período de importação.
            var order = imported.Values.OrderBy(t => t.Date).ThenBy(t => t.Id).ToList();
            var creditEvidence = BuildCreditOperationEvidence(order);
            var cardPix = CardPixFunding.Match(order.Select(t => (t, linkOf[t.Id].Kind)));
            foreach (var t in order)
            {
                var link = linkOf[t.Id];
                postings.TryGetValue(t.Id, out var existing);
                // Débito de operação de crédito cuja própria série já foi decidida como despesa pelo usuário: a decisão é reaplicada (nunca persistida como se fosse humana).
                var resolution = existing?.Resolution;
                if (resolution is null && creditEvidence.TryGetValue(t.Id, out var evidence))
                {
                    resolution = PluggyCreditOperationHistory.Learn(evidence, creditEvidence.Values.ToList());
                    // Em ordem cronológica: o mês reconhecido agora já é histórico tratado para o seguinte, na mesma passada.
                    if (resolution is not null) creditEvidence[t.Id] = evidence with { Treatment = PriorTreatment.LearnedExpense };
                }
                // Pix pago com o cartão comprovado pelas duas pontas na conta: é cobrança da fatura, sem pedir decisão (e sem gravar uma decisão que o usuário não tomou).
                if (resolution is null && cardPix.ContainsKey(t.Id)) resolution = PluggyResolution.AsCardPurchase;
                var billClosing = t.BillId is null ? null : bills.GetValueOrDefault(link.Id)?.GetValueOrDefault(t.BillId)?.ClosingDate;
                var movement = PluggyFinancialMapper.Decide(ImportedFacts.From(t, link, billClosing), today, resolution);
                if (existing?.Resolution is null && resolution == PluggyResolution.AsCardPurchase && movement.Disposition == PluggyDisposition.CardPurchase) movement = movement with { Reason = "CardPixFunded" };
                if (movement.Disposition == PluggyDisposition.OutOfRange)
                {
                    // Rastro antigo, sem efeito e sem decisão do usuário, de algo anterior ao início da importação: sai da fila e não é contabilizado.
                    if (existing is { Resolution: null, State: PluggyPostingState.NeedsReview or PluggyPostingState.WaitingPosted }) existing.Ignore("BeforeImportFrom", null, now);
                    outOfRange++; continue;
                }
                decisions[t.Id] = movement;
                if (existing is null)
                {
                    var posting = PluggyPosting.Create(workspaceId, t.Id, link.Id, now);
                    // Categoria na criação: só etapas locais (regra do domínio e categoria da Pluggy já existente). Nunca IA nem criação de categoria na sincronização.
                    if (movement.Direction is { } direction) ClassifyNewPosting(posting, t, link, movement, direction);
                    db.PluggyPostings.Add(posting);
                    postings[t.Id] = posting;
                }
            }

            // 1b) Ação manual do usuário (confirmar, rejeitar, desfazer): validada agora, com o orçamento travado; inválida ou em conflito, nada mais acontece.
            if (manual is not null && !PrepareManual(manual, linkOf)) return new(0, 0, 0, 0, 0, 0, 0, 0, 0);

            // 2) Desfaz pares cujo dado de origem mudou ou cuja outra ponta foi cancelada pelo usuário; depois pareia o que sobrou.
            UnwindBrokenPairs();
            // Antes do pareamento: o crédito de um pagamento já registrado não pode sair à procura de outro débito de mesmo valor.
            CoverCreditsOfRecordedPayments(linkOf);
            var pairing = Pair(linkOf);
            var confirmedIncome = FindConfirmedExternalIncome(order);

            // 3) Aplica movimentos bancários, transferências e compras de cartão; salva; só então pagamentos de fatura (dependem das faturas salvas).
            foreach (var t in order)
            {
                if (!decisions.TryGetValue(t.Id, out var movement)) continue;
                await ApplyOneAsync(t, linkOf[t.Id], movement, pairing, confirmedIncome, ct);
            }
            ApplyTransfers(pairing, linkOf);
            ClearStaleLinkReviews();
            await db.SaveChangesAsync(ct);
            // 4) Fechamento informado pela instituição (independe de conciliação), pagamentos de fatura reconhecidos, limpeza de faturas calculadas
            // que ficaram vazias, estado de conciliação de cada fatura e referência de saldo das contas. Tudo idempotente.
            RecordInstitutionClosures();
            await db.SaveChangesAsync(ct);
            await ApplyBillPaymentsAsync(pairing, linkOf, ct);
            review -= CoverCreditsOfRecordedPayments(linkOf); // créditos dos pagamentos registrados nesta passada, contados há pouco como revisão
            await db.SaveChangesAsync(ct);
            await RemoveStaleInvoicesAsync(ct);
            await db.SaveChangesAsync(ct);
            await EvaluateBillsAsync(ct);
            await UpdateBalanceAnchorsAsync(ct);
            await db.SaveChangesAsync(ct);
            // Transferências previstas cumpridas (ou liberadas, se a transferência foi desfeita) por esta passada: associação só quando inequívoca.
            await Saldo360.Infrastructure.Transfers.PlannedTransferReconciler.ReconcileAsync(db, workspaceId, now, ct);
            // Despesas fixas (PROJ-05): o valor informado pelo banco vira o valor confirmado da competência quando a associação é segura (idempotente; nunca sobrescreve confirmação manual).
            await Saldo360.Infrastructure.Recurrences.PendingBankConfirmationProcessor.ProcessAsync(db, workspaceId, DateOnly.FromDateTime(now.UtcDateTime), now, ct);
            // Despesas fixas: vínculo automático somente com correspondência única e confiável; o resto fica "a revisar". O débito conciliado pode herdar categoria sem mudar o caixa.
            await Saldo360.Infrastructure.Recurrences.FixedObligationReconciler.ReconcileAsync(db, workspaceId, DateOnly.FromDateTime(now.UtcDateTime), now, ct, automaticDebitOptions);
            return new PluggyApplySummary(created, updated, waiting, review, covered, transfersPaired, billsPaired, outOfRange, unchanged)
            {
                PurchasesRehomed = rehomed, CardCreditsApplied = creditsApplied, InvoicesClosedByInstitution = closuresRecorded, StaleInvoicesRemoved = staleInvoicesRemoved,
                BillsEvaluated = billsEvaluated, BalanceAnchorsUpdated = anchorsUpdated,
            };
        }

        /// <summary>Evidência por débito de operação de crédito: como cada movimentação foi tratada (decisão do usuário, regra aprendida ou outra). Só contas bancárias; cartões não entram.</summary>
        private Dictionary<Guid, CreditOperationEvidence> BuildCreditOperationEvidence(List<PluggyImportedTransaction> order)
        {
            var result = new Dictionary<Guid, CreditOperationEvidence>();
            foreach (var t in order)
            {
                if (PluggyOperationCodes.Normalize(t.OperationType) != PluggyCreditOperationHistory.OperationCode || t.Date is not { } date || t.Status != PluggyTransactionStatus.Posted) continue;
                if (linkOfImported.TryGetValue(t.Id, out var l) && l.Kind != PluggyLinkedAccountKind.Bank) continue;
                postings.TryGetValue(t.Id, out var posting);
                var treatment = posting is { State: PluggyPostingState.Applied, Kind: PluggyPostingKind.BankMovement }
                    ? posting.Resolution == PluggyResolution.AsExpense && posting.ResolvedByUserId is not null ? PriorTreatment.UserExpense
                        : posting.Resolution is null ? PriorTreatment.LearnedExpense : PriorTreatment.Other
                    : PriorTreatment.Other;
                result[t.Id] = new(t.Id, AccountKey(t), PluggyCreditOperationHistory.OperationCode, Math.Abs(t.Amount ?? 0m), t.Description ?? t.DescriptionRaw ?? string.Empty,
                    PluggyFinancialMapper.BusinessDate(date), string.Equals(t.Type, "DEBIT", StringComparison.OrdinalIgnoreCase), treatment);
            }
            return result;
        }

        private static Guid AccountKey(PluggyImportedTransaction t) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"{t.ConnectionId:N}:{t.PluggyAccountId}")));

        private void ClassifyNewPosting(PluggyPosting posting, PluggyImportedTransaction t, PluggyAccountLink link, PluggyMovement movement, CategoryType direction)
        {
            var input = new FinancialClassificationInput(posting.Id.ToString("N"), movement.Description, movement.Amount, movement.Date,
                direction == CategoryType.Income ? FinancialMovementKind.Income : FinancialMovementKind.Expense, t.Category, t.OperationType, "Pluggy",
                IsCardPurchase: link.Kind == PluggyLinkedAccountKind.Card);
            if (movement.Disposition == PluggyDisposition.BankMovement
                && FinancialExternalCategoryCatalog.ResolveNonRevenue(t.OperationType, movement.Description, direction, categories) is { } nonRevenue)
            {
                posting.RecordClassification(nonRevenue, PluggyCategorySource.Rule, FinancialExternalCategoryCatalog.NonRevenueMethod, FinancialExternalCategoryCatalog.NonRevenueReason, false, now);
                return;
            }
            if (FinancialClassificationRules.Evaluate(input) is { } rule)
            {
                posting.RecordClassification(null, PluggyCategorySource.Rule, FinancialClassificationVersions.Rules, rule.Reason, rule.NeedsReview, now);
                return;
            }
            if (FinancialExternalCategoryCatalog.ResolveExisting(t.Category, direction, categories) is { } mapped)
                posting.RecordClassification(mapped, PluggyCategorySource.Pluggy, FinancialClassificationVersions.Catalog, "Categoria informada pelo banco", false, now);
            else if (movement.Disposition is PluggyDisposition.BankMovement or PluggyDisposition.CardPurchase
                && FinancialExternalCategoryCatalog.ResolveCorroborated(t.Category, t.OperationType, movement.Description, direction, categories) is { } corroborated)
                posting.RecordClassification(corroborated, PluggyCategorySource.Rule, FinancialExternalCategoryCatalog.CorroboratedMethod, FinancialExternalCategoryCatalog.CorroboratedReason, false, now);
            else if (movement.Disposition == PluggyDisposition.CardPurchase && direction == CategoryType.Expense
                && FinancialExternalCategoryCatalog.ResolveCardMcc(t.MerchantCategoryCode, t.Category, categories) is { } byMcc)
                posting.RecordClassification(byMcc, PluggyCategorySource.Rule, FinancialExternalCategoryCatalog.CardMccMethod, "Ramo do estabelecimento informado no cartão (MCC)", false, now);
            else if (movement.Disposition == PluggyDisposition.BankMovement
                && FinancialExternalCategoryCatalog.ResolveBankOperation(t.OperationType, t.Category, direction, categories) is { } byOperation)
                posting.RecordClassification(byOperation, PluggyCategorySource.Rule, FinancialExternalCategoryCatalog.BankOperationMethod, "Tipo de operação informado pelo banco", false, now);
        }

        // ---- Carga ------------------------------------------------------------------------------------------------------

        private async Task LoadCoreAsync(CancellationToken ct)
        {
            var txIds = postings.Values.Where(p => p.FinancialTransactionId != null).Select(p => p.FinancialTransactionId!.Value).ToList();
            foreach (var t in await db.FinancialTransactions.Where(t => t.WorkspaceId == workspaceId && txIds.Contains(t.Id)).ToListAsync(ct)) coreTransactions[t.Id] = t;
            var transferIds = postings.Values.Where(p => p.FinancialTransferId != null).Select(p => p.FinancialTransferId!.Value).Distinct().ToList();
            foreach (var t in await db.FinancialTransfers.Where(t => t.WorkspaceId == workspaceId && transferIds.Contains(t.Id)).ToListAsync(ct)) coreTransfers[t.Id] = t;
            var paymentIds = postings.Values.Where(p => p.CreditCardInvoicePaymentId != null).Select(p => p.CreditCardInvoicePaymentId!.Value).ToList();
            foreach (var p in await db.FinancialCreditCardInvoicePayments.Where(p => p.WorkspaceId == workspaceId && paymentIds.Contains(p.Id)).ToListAsync(ct)) corePayments[p.Id] = p;
            var adjustmentIds = postings.Values.Where(p => p.CreditCardInvoiceAdjustmentId != null).Select(p => p.CreditCardInvoiceAdjustmentId!.Value).ToList();
            foreach (var a in await db.FinancialCreditCardInvoiceAdjustments.Where(a => a.WorkspaceId == workspaceId && adjustmentIds.Contains(a.Id)).ToListAsync(ct)) adjustments[a.Id] = a;
            foreach (var used in await db.FinancialCreditCardInvoiceAdjustments.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.ExternalId.StartsWith("pluggy:"))
                         .Select(a => new { a.CreditCardId, a.ExternalId }).ToListAsync(ct)) usedAdjustmentExternalIds.Add((used.CreditCardId, used.ExternalId));
            var cardIds = links.Values.Where(l => l.CreditCardId != null).Select(l => l.CreditCardId!.Value).ToList();
            foreach (var c in await db.FinancialCreditCards.Where(c => c.WorkspaceId == workspaceId && cardIds.Contains(c.Id)).ToListAsync(ct)) cards[c.Id] = c;
            foreach (var i in await db.FinancialCreditCardInvoices.Where(i => i.WorkspaceId == workspaceId && cardIds.Contains(i.CreditCardId)).ToListAsync(ct)) invoices[(i.CreditCardId, i.ClosingDate)] = i;
        }

        // ---- Ações manuais sobre vínculos -----------------------------------------------------------------------------------

        private void AddRejection(Guid postingA, Guid postingB)
        {
            var key = PluggyTransferRejection.Order(postingA, postingB);
            if (!rejected.Add(key)) return;
            var row = PluggyTransferRejection.Create(workspaceId, postingA, postingB, userId, now);
            rejectionRows[key] = row;
            db.PluggyTransferRejections.Add(row);
        }

        private void RemoveRejection(Guid postingA, Guid postingB)
        {
            var key = PluggyTransferRejection.Order(postingA, postingB);
            if (rejected.Remove(key) && rejectionRows.Remove(key, out var row)) db.PluggyTransferRejections.Remove(row);
        }

        /// <returns>Falso quando a ação é inválida ou está em conflito (nada mais deve ser feito nem gravado).</returns>
        private bool PrepareManual(ManualIntent intent, Dictionary<Guid, PluggyAccountLink> linkOf)
        {
            var byPosting = postings.Values.ToDictionary(p => p.Id);
            var importedOf = postings.ToDictionary(kv => kv.Value.Id, kv => kv.Key);
            bool Fail(PluggyManualOutcome outcome, string? reason) { ManualResult = new(outcome, reason); return false; }
            bool Succeed(PluggyManualOutcome outcome) { ManualResult = new(outcome); return true; }
            TransferSide? SideOf(PluggyPosting p)
            {
                var importedId = importedOf[p.Id];
                if (!decisions.TryGetValue(importedId, out var movement) || !imported.TryGetValue(importedId, out var transaction)) return null;
                var link = linkOf[importedId];
                return new TransferSide(p.Id, link.Id, link.FinancialAccountId, link.Kind, movement.Disposition, movement.IsDebit, movement.Amount, movement.Date,
                    PluggyOperationCodes.Normalize(transaction.OperationType), p.State, p.Kind, p.CounterpartPostingId, p.Resolution);
            }

            switch (intent)
            {
                case ManualConfirm confirm:
                {
                    if (confirm.PostingId == confirm.CounterpartPostingId) return Fail(PluggyManualOutcome.Invalid, PluggyTransferEligibility.Reasons.SameAccount);
                    if (!byPosting.TryGetValue(confirm.PostingId, out var a) || !byPosting.TryGetValue(confirm.CounterpartPostingId, out var b)) return Fail(PluggyManualOutcome.NotFound, null);
                    if (SideOf(a) is not { } sideA || SideOf(b) is not { } sideB) return Fail(PluggyManualOutcome.Invalid, PluggyTransferEligibility.Reasons.EndUnavailable);
                    if (PluggyTransferEligibility.AlreadyLinkedToEachOther(sideA, sideB))
                    {
                        // Repetir a confirmação não gera efeito financeiro algum; só o primeiro registro do usuário sobre um vínculo inferido muda a origem do vínculo.
                        var upgrade = a.LinkOrigin != PluggyLinkOrigin.UserConfirmed || b.LinkOrigin != PluggyLinkOrigin.UserConfirmed;
                        if (upgrade) { a.ConfirmLink(userId, now); b.ConfirmLink(userId, now); }
                        return Succeed(upgrade ? PluggyManualOutcome.Done : PluggyManualOutcome.AlreadyDone);
                    }
                    if (PluggyTransferEligibility.UsedByAnotherLink(sideA, sideB)) return Fail(PluggyManualOutcome.Conflict, PluggyTransferEligibility.Reasons.EndUsedElsewhere);
                    if (PluggyTransferEligibility.Check(sideA, sideB) is { } reason)
                        return Fail(reason == PluggyTransferEligibility.Reasons.EndUsedElsewhere ? PluggyManualOutcome.Conflict : PluggyManualOutcome.Invalid, reason);
                    // A confirmação do usuário supera uma rejeição anterior do mesmo par.
                    RemoveRejection(a.Id, b.Id);
                    var (debit, credit) = sideA.IsDebit ? (a, b) : (b, a);
                    forcedTransfers.Add((importedOf[debit.Id], importedOf[credit.Id]));
                    return Succeed(PluggyManualOutcome.Done);
                }
                case ManualReject reject:
                {
                    if (reject.PostingId == reject.CounterpartPostingId) return Fail(PluggyManualOutcome.Invalid, PluggyTransferEligibility.Reasons.SameAccount);
                    if (!byPosting.TryGetValue(reject.PostingId, out var a) || !byPosting.TryGetValue(reject.CounterpartPostingId, out var b)) return Fail(PluggyManualOutcome.NotFound, null);
                    if (a.State == PluggyPostingState.Applied && a.Kind == PluggyPostingKind.Transfer && a.CounterpartPostingId == b.Id) return Fail(PluggyManualOutcome.Conflict, "AlreadyLinked");
                    if (rejected.Contains(PluggyTransferRejection.Order(a.Id, b.Id))) return Succeed(PluggyManualOutcome.AlreadyDone);
                    AddRejection(a.Id, b.Id);
                    return Succeed(PluggyManualOutcome.Done);
                }
                case ManualUndo undo:
                {
                    if (!byPosting.TryGetValue(undo.PostingId, out var a)) return Fail(PluggyManualOutcome.NotFound, null);
                    if (a.State != PluggyPostingState.Applied || a.Kind != PluggyPostingKind.Transfer || a.CounterpartPostingId is not { } counterpartId || !byPosting.TryGetValue(counterpartId, out var b))
                    {
                        // Desfazer de novo, depois de desfeito, não repete efeito: o par rejeitado indica que já foi desfeito.
                        var wasUndone = rejected.Any(r => r.First == undo.PostingId || r.Second == undo.PostingId);
                        return wasUndone ? Succeed(PluggyManualOutcome.AlreadyDone) : Fail(PluggyManualOutcome.Invalid, "NotLinked");
                    }
                    // Cancela a transferência e devolve as duas pontas à interpretação própria de cada evidência (movimento comum ou revisão); os movimentos reais permanecem.
                    UnwindPair(a, b, "UserUndone");
                    AddRejection(a.Id, b.Id);
                    return Succeed(PluggyManualOutcome.Done);
                }
                case ManualRefundConfirm refund:
                {
                    if (!byPosting.TryGetValue(refund.PostingId, out var credit) || refundOriginal is not { } original) return Fail(PluggyManualOutcome.NotFound, null);
                    var importedId = importedOf[credit.Id];
                    if (!decisions.TryGetValue(importedId, out var movement) || !imported.ContainsKey(importedId)) return Fail(PluggyManualOutcome.Invalid, RefundReasons.EndUnavailable);
                    var creditLink = linkOf[importedId];
                    // Idempotência: o mesmo crédito já devolve esta despesa. Outra despesa = conflito (um crédito devolve uma única despesa).
                    if (credit.State == PluggyPostingState.Applied && credit.Kind == PluggyPostingKind.BankRefund)
                    {
                        var active = refundLinks.FirstOrDefault(l => l.IsActive && l.RefundTransactionId == credit.FinancialTransactionId);
                        return active?.OriginalTransactionId == original.Id ? Succeed(PluggyManualOutcome.AlreadyDone) : Fail(PluggyManualOutcome.Conflict, RefundReasons.AlreadyRefund);
                    }
                    if (creditLink.Kind != PluggyLinkedAccountKind.Bank || creditLink.FinancialAccountId is null || movement.IsDebit) return Fail(PluggyManualOutcome.Invalid, RefundReasons.NotCredit);
                    if (credit.Resolution == PluggyResolution.Ignore) return Fail(PluggyManualOutcome.Invalid, PluggyTransferEligibility.Reasons.ManualDecision);
                    var usable = credit.State == PluggyPostingState.NeedsReview || (credit.State == PluggyPostingState.Applied && credit.Kind == PluggyPostingKind.BankMovement);
                    if (!usable) return Fail(credit.State is PluggyPostingState.Applied or PluggyPostingState.Covered ? PluggyManualOutcome.Conflict : PluggyManualOutcome.Invalid,
                        credit.State is PluggyPostingState.Applied or PluggyPostingState.Covered ? PluggyTransferEligibility.Reasons.EndUsedElsewhere : PluggyTransferEligibility.Reasons.EndUnavailable);
                    var evidence = movement.Disposition is PluggyDisposition.TransferProbe or PluggyDisposition.BankMovement
                        || (movement.Disposition == PluggyDisposition.Review && movement.Reason is "PossibleRefund" or "PossibleRefundByDescription");
                    if (!evidence) return Fail(PluggyManualOutcome.Invalid, RefundReasons.NotRefundEvidence);
                    if (original.Type != CategoryType.Expense || original.Origin is FinancialTransactionOrigin.CreditCardInvoicePayment or FinancialTransactionOrigin.DebtInstallmentPayment
                        || original.Origin == FinancialTransactionOrigin.PluggyRefund) return Fail(PluggyManualOutcome.Invalid, RefundReasons.OriginalNotConsumption);
                    if (original.IsCancelled) return Fail(PluggyManualOutcome.Invalid, RefundReasons.OriginalCancelled);
                    if (movement.Date < original.TransactionDate) return Fail(PluggyManualOutcome.Invalid, RefundReasons.OriginalAfterCredit);
                    // Limite validado aqui, dentro da transação com o orçamento travado: duas confirmações concorrentes nunca somam mais que o valor da despesa.
                    if (originalRefunded + movement.Amount > original.Amount) return Fail(PluggyManualOutcome.Invalid, RefundReasons.ExceedsRefundable);

                    if (credit.State == PluggyPostingState.Applied && credit.FinancialTransactionId is { } previous) CancelCore(previous); // era receita: a devolução a substitui
                    var refundTransaction = FinancialTransaction.CreateBankRefund(workspaceId, creditLink.FinancialAccountId.Value, movement.Description, movement.Amount, movement.Date, userId, now);
                    db.FinancialTransactions.Add(refundTransaction);
                    coreTransactions[refundTransaction.Id] = refundTransaction;
                    credit.ApplyBankRefund(refundTransaction.Id, movement.Amount, movement.Date, now);
                    var row = FinancialBankRefund.Create(workspaceId, refundTransaction.Id, original.Id, movement.Amount, userId, now);
                    db.FinancialBankRefunds.Add(row);
                    refundLinks.Add(row);
                    return Succeed(PluggyManualOutcome.Done);
                }
                case ManualRefundUndo undoRefund:
                {
                    if (!byPosting.TryGetValue(undoRefund.PostingId, out var credit)) return Fail(PluggyManualOutcome.NotFound, null);
                    if (credit.State != PluggyPostingState.Applied || credit.Kind != PluggyPostingKind.BankRefund) return Fail(PluggyManualOutcome.Invalid, RefundReasons.NotRefund);
                    // Remove só a redução de consumo: o crédito real é preservado. O motor reavalia a evidência na mesma passada (receita comum, ou revisão se a
                    // descrição ainda sugerir devolução) e NUNCA recria o vínculo sozinho.
                    CancelRefundEffects(credit);
                    credit.Review("RefundUndone", now);
                    return Succeed(PluggyManualOutcome.Done);
                }
            }
            return true;
        }

        private void CancelRefundEffects(PluggyPosting credit)
        {
            foreach (var link in refundLinks.Where(l => l.IsActive && l.RefundTransactionId == credit.FinancialTransactionId)) link.Cancel(userId, now);
            if (credit.FinancialTransactionId is { } transactionId) CancelCore(transactionId);
        }

        /// <returns>Verdadeiro se o crédito-devolução segue estável (nada a fazer); falso se a origem mudou e o vínculo foi desfeito para reavaliação.</returns>
        private bool RefundStable(PluggyPosting posting, PluggyMovement movement)
        {
            var core = posting.FinancialTransactionId is { } id && coreTransactions.TryGetValue(id, out var found) ? found : null;
            if (core is null || core.IsCancelled)
            {
                foreach (var link in refundLinks.Where(l => l.IsActive && l.RefundTransactionId == posting.FinancialTransactionId)) link.Cancel(userId, now);
                posting.Ignore("UserCancelled", null, now);
                return true;
            }
            if (posting.AppliedAmount == movement.Amount && posting.AppliedDate == movement.Date) { unchanged++; return true; }
            // O valor ou a data do banco mudaram: o vínculo (que guarda o valor devolvido) deixa de valer. Desfaz e reavalia; nada é apagado.
            CancelRefundEffects(posting);
            posting.Review("SourceChanged", now);
            return false;
        }

        private static class RefundReasons
        {
            public const string EndUnavailable = PluggyTransferEligibility.Reasons.EndUnavailable;
            public const string AlreadyRefund = "AlreadyRefund";
            public const string NotCredit = "NotCredit";
            public const string NotRefundEvidence = "NotRefundEvidence";
            public const string OriginalNotConsumption = "OriginalNotConsumption";
            public const string OriginalCancelled = "OriginalCancelled";
            public const string OriginalAfterCredit = "OriginalAfterCredit";
            public const string ExceedsRefundable = "ExceedsRefundable";
            public const string NotRefund = "NotRefund";
        }

        // ---- Prévia -----------------------------------------------------------------------------------------------------

        private static string EffectOf(PluggyPostingState state, PluggyPostingKind kind, CategoryType? appliedType, string? importedType)
        {
            if (state == PluggyPostingState.Covered) return "Evidence";
            if (state != PluggyPostingState.Applied) return "None";
            var debit = string.Equals(importedType, "DEBIT", StringComparison.OrdinalIgnoreCase);
            return kind switch
            {
                PluggyPostingKind.BankMovement => appliedType == CategoryType.Income ? "Income" : "Expense",
                PluggyPostingKind.Transfer => debit ? "TransferOut" : "TransferIn",
                PluggyPostingKind.CardPurchase => "CardExpense",
                PluggyPostingKind.CardBillPayment => "BillPayment",
                PluggyPostingKind.CardCredit => "CardCredit",
                PluggyPostingKind.BankRefund => "Refund",
                _ => "None",
            };
        }

        /// <summary>
        /// Cadeia de cada movimento importado: o que o posting era antes da passada e o que o motor atual o deixou. Sem filtro, só o que muda ou exige decisão;
        /// com filtro (valor e/ou período), tudo que casa, inclusive o que ficou fora do período de importação e nunca ganhou posting.
        /// </summary>
        internal IReadOnlyList<PluggyRecoveryItem> BuildPreviewItems(IReadOnlyDictionary<Guid, PostingSnapshot> before, PluggyRecoveryFilter filter, out int total, out int willChange,
            out int needsDecision, out IReadOnlyList<PluggyRecoveryReasonCount> reasons)
        {
            var filtered = filter.Amount is not null || filter.From is not null || filter.To is not null;
            var items = new List<PluggyRecoveryItem>();
            willChange = 0; needsDecision = 0;
            foreach (var t in imported.Values.OrderBy(t => t.Date).ThenBy(t => t.Id))
            {
                var date = t.Date is { } d ? PluggyFinancialMapper.BusinessDate(d) : (DateOnly?)null;
                var valueInBrl = string.IsNullOrEmpty(t.Currency) || string.Equals(t.Currency, "BRL", StringComparison.OrdinalIgnoreCase) ? t.Amount : t.AmountInBrl;
                if (filter.Amount is { } wanted && (valueInBrl is null || Math.Abs(valueInBrl.Value) != wanted)) continue;
                if (filter.From is { } from && (date is null || date < from)) continue;
                if (filter.To is { } to && (date is null || date > to)) continue;
                var link = linkOfImported[t.Id];
                postings.TryGetValue(t.Id, out var posting);
                decisions.TryGetValue(t.Id, out var movement);
                before.TryGetValue(t.Id, out var snapshot);
                var current = snapshot is null
                    ? new PluggyInterpretation("None", "None", null, "None")
                    : new PluggyInterpretation(snapshot.State.ToString(), snapshot.Kind.ToString(), snapshot.Reason, EffectOf(snapshot.State, snapshot.Kind, snapshot.AppliedType, t.Type));
                PluggyInterpretation proposed;
                string outcome; string? note = null;
                if (posting is null)
                {
                    // Fora do período de importação da conta (ou sem decisão): nunca gera posting nem efeito.
                    proposed = new("OutOfRange", "None", "BeforeImportFrom", "None");
                    outcome = "Unchanged"; note = "NoPosting";
                }
                else
                {
                    proposed = new(posting.State.ToString(), posting.Kind.ToString(), posting.Reason, EffectOf(posting.State, posting.Kind, posting.AppliedType, t.Type));
                    var applied = posting.State is PluggyPostingState.Applied or PluggyPostingState.Covered;
                    // Crédito do cartão já comprovado pelo débito do banco: não há o que decidir, mesmo que a descrição sozinha não o identifique como pagamento.
                    var proven = posting is { State: PluggyPostingState.Covered, CounterpartPostingId: not null };
                    var decide = posting.LinkReviewReason is not null || posting.State == PluggyPostingState.NeedsReview
                        || (applied && !proven && movement?.Disposition == PluggyDisposition.Review);
                    if (decide)
                    {
                        outcome = "NeedsDecision";
                        note = posting.LinkReviewReason ?? (applied ? "Rule:" + movement?.Reason : posting.Reason);
                    }
                    else
                    {
                        var unchanged = current == proposed && snapshot is not null
                            && snapshot.AppliedAmount == posting.AppliedAmount && snapshot.AppliedDate == posting.AppliedDate
                            && snapshot.CounterpartPostingId == posting.CounterpartPostingId;
                        outcome = unchanged ? "Unchanged" : "WillChange";
                        if (!unchanged && current == proposed) note = "AppliedEvidenceChanged";
                    }
                }
                if (outcome == "WillChange") willChange++;
                if (outcome == "NeedsDecision") needsDecision++;
                if (!filtered && outcome is "Unchanged") continue;
                items.Add(new PluggyRecoveryItem(posting?.Id, t.Id, link.Id, link.DisplayName, date,
                    valueInBrl is { } amount ? decimal.Round(Math.Abs(amount), 2, MidpointRounding.AwayFromZero).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : null,
                    string.Equals(t.Type, "DEBIT", StringComparison.OrdinalIgnoreCase) ? "Expense" : string.Equals(t.Type, "CREDIT", StringComparison.OrdinalIgnoreCase) ? "Income" : null,
                    PluggyFinancialMapper.Describe(t.Description, t.DescriptionRaw), t.OperationType, t.Status.ToString(), current, proposed, outcome, note));
            }
            total = items.Count;
            reasons = items.Where(item => item.Outcome == "NeedsDecision").GroupBy(item => item.Note ?? "Unspecified")
                .Select(group => new PluggyRecoveryReasonCount(group.Key, group.Count()))
                .OrderByDescending(group => group.Count).ThenBy(group => group.Reason, StringComparer.Ordinal).ToList();
            return items.Skip(filter.Offset).Take(Math.Clamp(filter.Take, 1, 500)).ToList();
        }

        // ---- Pares ------------------------------------------------------------------------------------------------------

        private sealed record Pairs(IReadOnlyList<(Guid Source, Guid Target)> Transfers, IReadOnlyList<(Guid Card, Guid Bank)> Bills, IReadOnlySet<Guid> TransferAmbiguous, IReadOnlySet<Guid> BillAmbiguous,
            IReadOnlySet<Guid> TransferPaired, IReadOnlySet<Guid> BillPaired, IReadOnlyList<(Guid BillPaymentId, Guid Bank)> BillEvidence, IReadOnlySet<Guid> TransferDateMismatch);

        private static bool Settled(PluggyPosting p) => p.CounterpartPostingId is not null && p.State is PluggyPostingState.Applied or PluggyPostingState.Covered;

        private void UnwindBrokenPairs()
        {
            var byId = postings.Values.ToDictionary(p => p.Id);
            // O usuario pode ter cancelado, pelas telas existentes, o que a integracao gerou: a decisao dele prevalece e nao e recriada.
            foreach (var posting in postings.Values.Where(p => p.State == PluggyPostingState.Applied).ToList())
            {
                var cancelled = posting.Kind switch
                {
                    PluggyPostingKind.Transfer => posting.FinancialTransferId is { } tid && coreTransfers.TryGetValue(tid, out var tr) && tr.IsCancelled,
                    PluggyPostingKind.CardBillPayment => (posting.CreditCardInvoicePaymentId is { } pid && corePayments.TryGetValue(pid, out var pay) && pay.Status == FinancialCreditCardInvoicePaymentStatus.Cancelled)
                        || (posting.FinancialTransactionId is { } xid && coreTransactions.TryGetValue(xid, out var xt) && xt.IsCancelled),
                    _ => false,
                };
                if (cancelled) posting.Ignore("UserCancelled", null, now);
            }
            // Pagamento reconhecido por payments[] da fatura (sem ponta no cartão): se a saída bancária mudou, o pagamento é desfeito e reavaliado.
            foreach (var posting in postings.Values.Where(p => p.State == PluggyPostingState.Applied && p.Kind == PluggyPostingKind.CardBillPayment && p.CounterpartPostingId is null).ToList())
            {
                if (!decisions.TryGetValue(posting.ImportedTransactionId, out var movement)) continue;
                if (movement.Disposition is not (PluggyDisposition.BankMovement or PluggyDisposition.TransferProbe or PluggyDisposition.BankDebitBillHint)) continue;
                if (posting.AppliedAmount == movement.Amount && posting.AppliedDate == movement.Date) continue;
                if (posting.CreditCardInvoicePaymentId is { } paymentId) CancelInvoicePayment(paymentId);
                if (posting.FinancialTransactionId is { } transactionId) CancelCore(transactionId);
                posting.Review("SourceChanged", now);
            }
            foreach (var posting in postings.Values.Where(Settled).ToList())
            {
                if (posting.CounterpartPostingId is not { } counterpartId) continue; // já desfeito nesta passada pela outra ponta
                if (!decisions.TryGetValue(posting.ImportedTransactionId, out var movement)) continue;
                var counterpart = byId.GetValueOrDefault(counterpartId);
                var userBroke = counterpart is null || counterpart.State is PluggyPostingState.Ignored;
                var changed = posting.State == PluggyPostingState.Applied && movement.Disposition is PluggyDisposition.TransferCandidate or PluggyDisposition.TransferProbe or PluggyDisposition.BankMovement or PluggyDisposition.BankDebitBillHint
                    && (posting.AppliedAmount != movement.Amount || posting.AppliedDate != movement.Date);
                if (counterpart is not null && posting.LinkRuleVersion == PixReferenceRuleVersion)
                {
                    var reference = imported.GetValueOrDefault(posting.ImportedTransactionId)?.PixEndToEndFingerprint;
                    var otherReference = imported.GetValueOrDefault(counterpart.ImportedTransactionId)?.PixEndToEndFingerprint;
                    changed |= reference is not null && otherReference is not null && reference != otherReference;
                }
                if (!userBroke && !changed) continue;
                // Um dos lados mudou: cancela o que o par gerou e devolve as duas pontas para nova correspondência.
                if (counterpart is not null && !userBroke) UnwindPair(posting, counterpart, "SourceChanged");
                else if (posting.State == PluggyPostingState.Covered) posting.Review("BillPaymentWithoutBankDebit", now);
            }
            // Crédito que descrevia um pagamento desfeito acima volta a ser avaliado (um pagamento pode ter mais de um crédito apontando para ele).
            foreach (var posting in postings.Values.Where(p => p.State == PluggyPostingState.Covered && p.CounterpartPostingId is not null).ToList())
                if (byId.GetValueOrDefault(posting.CounterpartPostingId!.Value) is not { State: PluggyPostingState.Applied, Kind: PluggyPostingKind.CardBillPayment })
                    posting.Review("BillPaymentWithoutBankDebit", now);
        }

        /// <summary>
        /// Crédito do cartão que descreve um pagamento de fatura já registrado pela saída bancária: é evidência dele, não pendência, e não cria nem altera
        /// valor. Só com valor exato, data próxima e correspondência única no mesmo cartão:
        /// <list type="bullet">
        /// <item>crédito identificado como pagamento pelo banco: o pagamento ainda não pode ter a ponta do cartão (um segundo crédito igual pode ser outro pagamento);</item>
        /// <item>crédito genérico (o emissor não informa a operação): a fatura precisa informar exatamente um pagamento desse valor. Nunca pela descrição. Pode
        /// conviver com o crédito identificado, porque há emissor que envia o mesmo pagamento nas duas formas.</item>
        /// </list>
        /// </summary>
        private int CoverCreditsOfRecordedPayments(Dictionary<Guid, PluggyAccountLink> linkOf)
        {
            var invoiceById = invoices.Values.ToDictionary(i => i.Id);
            var recorded = new List<(PluggyPosting Posting, FinancialCreditCardInvoice Invoice, PairItem Item)>();
            foreach (var posting in postings.Values.Where(p => p.State == PluggyPostingState.Applied && p.Kind == PluggyPostingKind.CardBillPayment))
            {
                if (posting.CreditCardInvoicePaymentId is not { } paymentId || !corePayments.TryGetValue(paymentId, out var payment)
                    || payment.Status != FinancialCreditCardInvoicePaymentStatus.Active || !invoiceById.TryGetValue(payment.InvoiceId, out var invoice)) continue;
                recorded.Add((posting, invoice, new PairItem(posting.Id, posting.AccountLinkId, payment.Amount, payment.PaymentDate, false)));
            }
            if (recorded.Count == 0) return 0;

            var postingById = recorded.ToDictionary(r => r.Posting.Id, r => r.Posting);
            var count = 0;
            foreach (var link in links.Values.Where(l => l.Kind == PluggyLinkedAccountKind.Card && l.CreditCardId != null))
            {
                var ofCard = recorded.Where(r => r.Invoice.CreditCardId == link.CreditCardId).ToList();
                if (ofCard.Count == 0) continue;
                List<PairItem> Credits(Func<Guid, PluggyMovement, bool> matches) => decisions
                    .Where(d => linkOf[d.Key].Id == link.Id && postings[d.Key] is { Resolution: null, State: PluggyPostingState.WaitingPosted or PluggyPostingState.NeedsReview } && matches(d.Key, d.Value))
                    .Select(d => new PairItem(d.Key, link.Id, d.Value.Amount, d.Value.Date, false)).ToList();

                var identified = PluggyPairing.Match(Credits((_, m) => m.Disposition == PluggyDisposition.CardBillPayment),
                    ofCard.Where(r => r.Posting.CounterpartPostingId is null).Select(r => r.Item).ToList(), BillPaymentToleranceDays, differentLinks: true);
                var generic = PluggyPairing.Match(Credits((id, m) => IsGenericCardCredit(imported[id], m)),
                    ofCard.Where(r => ReportedPayments(r.Invoice.CreditCardId, r.Invoice).Count(p => p.Amount == r.Item.Amount
                        && Math.Abs(p.PaymentDate.DayNumber - r.Item.Date.DayNumber) <= BillEvidenceToleranceDays) == 1).Select(r => r.Item).ToList(),
                    BillEvidenceToleranceDays, differentLinks: true);

                foreach (var (creditId, paymentPostingId) in identified.Pairs) { postingById[paymentPostingId].AttachCardCredit(postings[creditId].Id, now); Cover(creditId, paymentPostingId); }
                foreach (var (creditId, paymentPostingId) in generic.Pairs) Cover(creditId, paymentPostingId);
            }
            return count;

            void Cover(Guid creditId, Guid paymentPostingId) { postings[creditId].Cover(paymentPostingId, now); covered++; count++; }
        }

        private static bool IsGenericCardCredit(PluggyImportedTransaction t, PluggyMovement movement) =>
            movement is { Disposition: PluggyDisposition.Review, Reason: "Card:CardCredit" } && !PluggyFinancialMapper.DescribesRefund(t.Description, t.DescriptionRaw);

        private void UnwindPair(PluggyPosting a, PluggyPosting b, string reason)
        {
            foreach (var p in new[] { a, b })
            {
                if (p.FinancialTransferId is { } transferId) CancelTransfer(transferId);
                if (p.CreditCardInvoicePaymentId is { } paymentId) CancelInvoicePayment(paymentId);
                if (p.FinancialTransactionId is { } transactionId) CancelCore(transactionId);
                p.Review(reason, now);
            }
        }

        private void CancelTransfer(Guid transferId)
        {
            if (coreTransfers.TryGetValue(transferId, out var transfer)) transfer.Cancel(userId, now);
        }

        private void CancelInvoicePayment(Guid paymentId)
        {
            if (corePayments.TryGetValue(paymentId, out var payment)) payment.Cancel(userId, now);
        }

        private void CancelCore(Guid transactionId)
        {
            if (!coreTransactions.TryGetValue(transactionId, out var core)) return;
            core.Cancel(userId, now);
        }

        private Pairs Pair(Dictionary<Guid, PluggyAccountLink> linkOf)
        {
            PairItem Item(Guid importedId, bool hint) => new(importedId, linkOf[importedId].Id, decisions[importedId].Amount,
                imported[importedId].Date is { } raw ? PluggyFinancialMapper.PairingDay(raw) : decisions[importedId].Date, hint);
            // Crédito já confirmado como devolução nunca é ponta de transferência nem de pagamento de fatura.
            bool Free(Guid importedId) => !Settled(postings[importedId]) && postings[importedId].State != PluggyPostingState.Ignored && postings[importedId].Kind != PluggyPostingKind.BankRefund;

            // Transferências só se casam com a mesma operação do banco nas duas pontas (PIX com PIX, TED com TED...), no mesmo dia bancário, com
            // correspondência única e sem par rejeitado pelo usuário; nunca por descrição. Pares confirmados manualmente entram primeiro e saem da disputa.
            bool Rejected(Guid a, Guid b) => rejected.Contains(PluggyTransferRejection.Order(postings[a].Id, postings[b].Id));
            var forcedEnds = forcedTransfers.SelectMany(f => new[] { f.Debit, f.Credit }).ToHashSet();
            var transferPairs = new List<(Guid Source, Guid Target)>(forcedTransfers.Select(f => (f.Debit, f.Credit)));
            var transferAmbiguous = new HashSet<Guid>();
            var dateMismatch = new HashSet<Guid>();
            var transferSides = decisions.Where(d => d.Value.Disposition is PluggyDisposition.TransferCandidate or PluggyDisposition.TransferProbe && Free(d.Key) && !forcedEnds.Contains(d.Key))
                .GroupBy(d => PluggyOperationCodes.Normalize(imported[d.Key].OperationType));
            foreach (var operation in transferSides)
            {
                var debits = operation.Where(d => d.Value.IsDebit).Select(d => Item(d.Key, false)).ToList();
                var credits = operation.Where(d => !d.Value.IsDebit).Select(d => Item(d.Key, false)).ToList();
                var result = PluggyPairing.Match(debits, credits, TransferToleranceDays, differentLinks: true,
                    (debit, credit) => Rejected(debit, credit) || PixFingerprint(debit) is not null || PixFingerprint(credit) is not null);
                transferPairs.AddRange(result.Pairs);
                transferAmbiguous.UnionWith(result.Ambiguous);
                var reviewDays = TransferDateMismatchDays;
                if (operation.Key == "PIX")
                {
                    var window = Math.Clamp(pluggyOptions.PixTransferReferenceWindowDays, 0, 7);
                    reviewDays = Math.Max(window, reviewDays);
                    foreach (var reference in debits.Concat(credits).Where(side => PixFingerprint(side.Id) is not null)
                        .GroupBy(side => PixFingerprint(side.Id), StringComparer.Ordinal))
                    {
                        var sides = reference.ToList();
                        if (sides.Count != 2)
                        {
                            if (sides.Count > 2) transferAmbiguous.UnionWith(sides.Select(side => side.Id));
                            continue;
                        }

                        var debit = sides[0];
                        var credit = sides[1];
                        if (!decisions[debit.Id].IsDebit || decisions[credit.Id].IsDebit || debit.Amount != credit.Amount
                            || imported[debit.Id].Amount is not < 0m || imported[credit.Id].Amount is not > 0m
                            || linkOf[debit.Id].FinancialAccountId is not { } sourceAccount
                            || linkOf[credit.Id].FinancialAccountId is not { } targetAccount || sourceAccount == targetAccount
                            || Math.Abs(debit.Date.DayNumber - credit.Date.DayNumber) > window || Rejected(debit.Id, credit.Id))
                            continue;

                        transferPairs.Add((debit.Id, credit.Id));
                    }
                }
                dateMismatch.UnionWith(PluggyPairing.DateMismatches(debits, credits, reviewDays, differentLinks: true, Rejected));
            }
            dateMismatch.ExceptWith(transferPairs.SelectMany(p => new[] { p.Source, p.Target }));
            dateMismatch.ExceptWith(transferAmbiguous);
            var transferResult = new PairingResult(transferPairs, transferAmbiguous);

            string? PixFingerprint(Guid id) => imported[id].PixEndToEndFingerprint;

            var cardPayments = decisions.Where(d => d.Value.Disposition == PluggyDisposition.CardBillPayment && Free(d.Key)).Select(d => Item(d.Key, false)).ToList();
            // Candidatos bancários: débitos sem decisão manual. Um débito já lançado como despesa pode ser reclassificado como pagamento de fatura.
            // PIX/TED que já formou transferência com outra conta integrada não pode ser, ao mesmo tempo, pagamento de fatura.
            var transferPaired = transferResult.Pairs.SelectMany(p => new[] { p.Source, p.Target }).ToHashSet();
            var bankDebits = decisions.Where(d => d.Value.IsDebit && linkOf[d.Key].Kind == PluggyLinkedAccountKind.Bank && postings[d.Key].Resolution is null && !transferPaired.Contains(d.Key)
                    && !(postings[d.Key].State == PluggyPostingState.Applied && postings[d.Key].Kind == PluggyPostingKind.CardBillPayment)
                    && (d.Value.Disposition == PluggyDisposition.BankDebitBillHint
                        || (d.Value.Disposition is PluggyDisposition.BankMovement or PluggyDisposition.TransferProbe && d.Value.Reason != "UserDecision" && AppliedAsBankMovementOrNew(postings[d.Key])))
                    && !Settled(postings[d.Key]) && postings[d.Key].State != PluggyPostingState.Ignored)
                .Select(d => Item(d.Key, d.Value.Disposition == PluggyDisposition.BankDebitBillHint)).ToList();
            var billResult = PluggyPairing.Match(cardPayments, bankDebits, BillPaymentToleranceDays, differentLinks: true);

            // Segunda evidência estruturada: payments[] informados pelo banco dentro da própria fatura (valor exato, data próxima, correspondência única).
            // Só concorre o débito que o banco rotulou como pagamento de cartão (categoria estruturada) ou que a descrição sugere; nunca a descrição sozinha.
            var cardPaired = billResult.Pairs.SelectMany(p => new[] { p.Source, p.Target }).ToHashSet();
            var consumed = billResult.Pairs.Select(p => (Amount: decisions[p.Target].Amount, Date: decisions[p.Target].Date)).ToList();
            // Pagamentos já registrados em rodadas anteriores (débito liquidado como pagamento de fatura) também explicam o payments[] correspondente:
            // sem isto, num reprocessamento o mesmo pagamento do banco voltaria a concorrer com outro débito de mesmo valor e data próxima.
            consumed.AddRange(postings.Values
                .Where(p => p.State == PluggyPostingState.Applied && p.Kind == PluggyPostingKind.CardBillPayment && p.CreditCardInvoicePaymentId != null && decisions.ContainsKey(p.ImportedTransactionId) && decisions[p.ImportedTransactionId].IsDebit)
                .Select(p => (Amount: decisions[p.ImportedTransactionId].Amount, Date: decisions[p.ImportedTransactionId].Date)));
            var evidenceItems = new List<PairItem>();
            foreach (var link in links.Values.Where(l => l.Kind == PluggyLinkedAccountKind.Card && l.CreditCardId != null))
            {
                if (!bills.TryGetValue(link.Id, out var linkBills)) continue;
                foreach (var bill in linkBills.Values.Where(b => b.ClosingDate is { } closing && closing <= today && b.TotalAmount is not null))
                    foreach (var payment in billPayments.GetValueOrDefault(bill.Id) ?? [])
                    {
                        // Este mesmo pagamento já foi reconhecido pelo crédito no cartão: não concorre com outro débito.
                        var index = consumed.FindIndex(c => c.Amount == payment.Amount && Math.Abs(c.Date.DayNumber - payment.PaymentDate.DayNumber) <= BillEvidenceToleranceDays);
                        if (index >= 0) { consumed.RemoveAt(index); continue; }
                        evidenceItems.Add(new PairItem(payment.Id, link.Id, payment.Amount, payment.PaymentDate, false));
                    }
            }
            var evidenceDebits = bankDebits.Where(d => !cardPaired.Contains(d.Id) && IsLabeledAsCardPayment(imported[d.Id], decisions[d.Id])).ToList();
            var evidenceResult = PluggyPairing.Match(evidenceItems, evidenceDebits, BillEvidenceToleranceDays, differentLinks: true);
            var billAmbiguous = billResult.Ambiguous.Concat(evidenceResult.Ambiguous.Where(id => evidenceDebits.Any(d => d.Id == id))).ToHashSet();

            return new(transferResult.Pairs, billResult.Pairs, transferResult.Ambiguous, billAmbiguous,
                transferResult.Pairs.SelectMany(p => new[] { p.Source, p.Target }).ToHashSet(),
                cardPaired.Concat(evidenceResult.Pairs.Select(p => p.Target)).ToHashSet(),
                evidenceResult.Pairs.Select(p => (BillPaymentId: p.Source, Bank: p.Target)).ToList(), dateMismatch);
        }

        private static readonly HashSet<string> PaymentReasons = new(StringComparer.Ordinal)
            { "BillPaymentWithoutBankDebit", "AmbiguousBankDebit", "NoInvoiceForPayment", "AmbiguousInvoiceForPayment", "PaymentExceedsInvoice" };

        private static bool IsLabeledAsCardPayment(PluggyImportedTransaction t, PluggyMovement movement) =>
            movement.Disposition == PluggyDisposition.BankDebitBillHint || FinancialCategoryMatching.Key(t.Category) == "credit card payment";

        private static bool AppliedAsBankMovementOrNew(PluggyPosting p) => p.State != PluggyPostingState.Applied || p.Kind == PluggyPostingKind.BankMovement;

        // ---- Aplicação por transação -------------------------------------------------------------------------------------

        private Dictionary<(Guid LinkId, string Payer), DateOnly> FindConfirmedExternalIncome(List<PluggyImportedTransaction> order)
        {
            var history = new Dictionary<(Guid, string), DateOnly>();
            foreach (var transaction in order)
            {
                if (!postings.TryGetValue(transaction.Id, out var posting)
                    || posting.Resolution != PluggyResolution.AsIncome
                    || posting.State != PluggyPostingState.Applied
                    || posting.Kind != PluggyPostingKind.BankMovement
                    || posting.FinancialTransactionId is not { } coreId
                    || !coreTransactions.TryGetValue(coreId, out var core)
                    || core.IsCancelled || core.Type != CategoryType.Income
                    || transaction.Date is not { } date
                    || ExternalIncomePayer(transaction) is not { } payer) continue;

                var key = (posting.AccountLinkId, payer);
                history.TryAdd(key, PluggyFinancialMapper.BusinessDate(date));
            }

            return history;
        }

        private static string? ExternalIncomePayer(PluggyImportedTransaction transaction)
        {
            if (transaction.Status != PluggyTransactionStatus.Posted
                || !string.Equals(transaction.Type, "CREDIT", StringComparison.OrdinalIgnoreCase)
                || transaction.ClassificationReason != "SameInstitutionTransfer"
                || PluggyFinancialMapper.DescribesRefund(transaction.Description, transaction.DescriptionRaw)) return null;

            var description = PluggyFinancialMapper.Normalize(transaction.Description);
            const string prefix = "entrada ";
            if (!description.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var payer = description[prefix.Length..];
            return payer.EndsWith(" ltda", StringComparison.Ordinal) && payer.Length > " ltda".Length ? payer : null;
        }

        private async Task ApplyOneAsync(PluggyImportedTransaction t, PluggyAccountLink link, PluggyMovement movement, Pairs pairs,
            IReadOnlyDictionary<(Guid LinkId, string Payer), DateOnly> confirmedIncome, CancellationToken ct)
        {
            var posting = postings[t.Id];
            if (posting.State == PluggyPostingState.Ignored) return;
            if (pairs.BillPaired.Contains(t.Id) || pairs.TransferPaired.Contains(t.Id)) return; // aplicado na fase de pares
            if (posting.State == PluggyPostingState.Applied && posting.Kind == PluggyPostingKind.BankRefund && RefundStable(posting, movement)) return;

            switch (movement.Disposition)
            {
                case PluggyDisposition.Waiting:
                    if (posting.State == PluggyPostingState.Applied || posting.State == PluggyPostingState.Covered) { unchanged++; break; }
                    posting.Wait(movement.Reason ?? "Pending", now); waiting++; break;
                case PluggyDisposition.Review:
                    // Crédito já contabilizado como receita que a regra atual leria como possível devolução: o efeito aplicado permanece (nada é removido em silêncio),
                    // mas a suspeita fica sinalizada para o usuário vincular o crédito à despesa devolvida.
                    if (posting.State == PluggyPostingState.Applied && posting.Kind == PluggyPostingKind.BankMovement && movement.Reason is "PossibleRefund" or "PossibleRefundByDescription")
                    { linkFlagged.Add(posting.Id); posting.SetLinkReview(movement.Reason, now); }
                    ToReview(posting, movement.Reason ?? "Unclassified"); break;
                case PluggyDisposition.BankDebitBillHint:
                    ToReview(posting, pairs.BillAmbiguous.Contains(t.Id) ? "AmbiguousCardBillPayment" : "UnconfirmedCardBillPayment"); break;
                case PluggyDisposition.TransferCandidate:
                    if (pairs.TransferAmbiguous.Contains(t.Id)) LinkDoubt(posting, "AmbiguousTransferCounterpart");
                    else if (pairs.TransferDateMismatch.Contains(t.Id)) LinkDoubt(posting, "TransferDateMismatch");
                    else if (posting.Resolution is null && ExternalIncomePayer(t) is { } payer
                        && confirmedIncome.TryGetValue((link.Id, payer), out var firstConfirmedDate)
                        && firstConfirmedDate < movement.Date)
                        ApplyBankMovement(t, link, movement, posting);
                    else ToReview(posting, "TransferWithoutCounterpart");
                    break;
                case PluggyDisposition.TransferProbe:
                    // Sem ponta oposta numa conta integrada é receita/despesa comum (PIX/TED com terceiros); só a dúvida real vai para revisão.
                    if (pairs.TransferAmbiguous.Contains(t.Id)) LinkDoubt(posting, "AmbiguousTransferCounterpart");
                    else if (pairs.BillAmbiguous.Contains(t.Id)) ToReview(posting, "AmbiguousCardBillPayment");
                    else
                    {
                        // Datas diferentes (mesmo valor em outra conta, a um dia de distância) é só uma suspeita: o movimento independente continua contabilizado
                        // como receita/despesa e a dúvida fica sinalizada para o usuário. Coincidência de valor em dias próximos nunca retém o movimento.
                        if (pairs.TransferDateMismatch.Contains(t.Id)) { linkFlagged.Add(posting.Id); posting.SetLinkReview("TransferDateMismatch", now); }
                        ApplyBankMovement(t, link, movement, posting);
                    }
                    break;
                case PluggyDisposition.CardBillPayment:
                    ToReview(posting, pairs.BillAmbiguous.Contains(t.Id) ? "AmbiguousBankDebit" : "BillPaymentWithoutBankDebit"); break;
                case PluggyDisposition.BankMovement:
                    if (pairs.BillAmbiguous.Contains(t.Id)) { ToReview(posting, "AmbiguousCardBillPayment"); break; }
                    ApplyBankMovement(t, link, movement, posting); break;
                case PluggyDisposition.CardPurchase:
                    await ApplyCardPurchaseAsync(t, link, movement, posting, ct); break;
                case PluggyDisposition.CardCredit:
                    ApplyCardCredit(t, link, movement, posting); break;
            }
        }

        /// <summary>Categoria do rastro apenas se existir no orcamento com o tipo certo; do contrario o lancamento nasce sem categoria (o usuario revisa).</summary>
        private Guid? ValidCategory(PluggyPosting posting, CategoryType type) =>
            posting.CategoryId is { } id && categories.Any(c => c.Id == id && c.Type == type && c.IsAvailable) ? id : null;

        /// <summary>
        /// Dúvida sobre o vínculo de uma ponta: marca a dúvida mesmo quando a ponta já está contabilizada (o efeito aplicado permanece, nada é removido em
        /// silêncio) e leva à fila apenas o que ainda não foi aplicado.
        /// </summary>
        private void LinkDoubt(PluggyPosting posting, string reason)
        {
            linkFlagged.Add(posting.Id);
            posting.SetLinkReview(reason, now);
            ToReview(posting, reason);
        }

        private void ClearStaleLinkReviews()
        {
            foreach (var posting in postings.Values)
                if (posting.LinkReviewReason is not null && !linkFlagged.Contains(posting.Id)) posting.SetLinkReview(null, now);
        }

        private void ToReview(PluggyPosting posting, string reason)
        {
            // O que já virou movimento permanece estável; só o que ainda não foi aplicado vai para a fila.
            if (posting.State is PluggyPostingState.Applied or PluggyPostingState.Covered) { unchanged++; return; }
            posting.Review(reason, now);
            review++;
        }

        private void ApplyBankMovement(PluggyImportedTransaction t, PluggyAccountLink link, PluggyMovement movement, PluggyPosting posting)
        {
            var type = movement.Direction!.Value;
            if (posting.State == PluggyPostingState.Applied && posting.Kind == PluggyPostingKind.BankMovement
                && posting.FinancialTransactionId is { } coreId && coreTransactions.TryGetValue(coreId, out var core))
            {
                if (core.IsCancelled) { posting.Ignore("UserCancelled", null, now); return; }
                if (core.AccountId == link.FinancialAccountId && core.Type == type)
                {
                    if (core.Amount != movement.Amount || core.TransactionDate != movement.Date || core.Description != movement.Description)
                    {
                        core.ApplyImportedSource(movement.Description, movement.Amount, movement.Date, userId, now);
                        posting.Resnapshot(movement.Amount, movement.Date, now);
                        updated++;
                    }
                    else unchanged++;
                    return;
                }
                // Conta ou sentido mudou: o lançamento antigo é cancelado e um novo é criado.
                core.Cancel(userId, now);
            }
            else if (posting.State == PluggyPostingState.Applied)
            {
                // Estava aplicado de outra forma (ex.: compra/par) e agora é movimento simples; mantém estável.
                unchanged++;
                return;
            }

            var created_ = FinancialTransaction.CreateFromPluggy(workspaceId, link.FinancialAccountId!.Value, ValidCategory(posting, type), type, movement.Description, movement.Amount, movement.Date, userId, now);
            db.FinancialTransactions.Add(created_);
            coreTransactions[created_.Id] = created_;
            posting.ApplyBankMovement(created_.Id, movement.Amount, movement.Date, type, now);
            created++;
        }

        private async Task ApplyCardPurchaseAsync(PluggyImportedTransaction t, PluggyAccountLink link, PluggyMovement movement, PluggyPosting posting, CancellationToken ct)
        {
            var card = cards[link.CreditCardId!.Value];
            if (posting.State == PluggyPostingState.Applied && posting.CreditCardPurchaseId is { } purchaseId)
            {
                var purchase = await db.FinancialCreditCardPurchases.Include(p => p.Installments).SingleAsync(p => p.WorkspaceId == workspaceId && p.Id == purchaseId, ct);
                if (purchase.Status == CreditCardPurchaseStatus.Cancelled) { posting.Ignore("UserCancelled", null, now); return; }
                // A fatura certa é a do banco (fechamento real, por billId). Compras alocadas antes por calendário migram para ela, sem mudar valor nem data.
                if (t.BillId is not null && bills.GetValueOrDefault(link.Id)?.ContainsKey(t.BillId) == true
                    && purchase.Installments.Select(i => i.InvoiceId).FirstOrDefault(id => id != null) is { } homeId && !invoices.Values.Any(i => i.Id == homeId && i.OfficialVersion > 0)
                    && InvoiceFor(card, link, movement.Date, t.BillId) is { } home && home.Id != homeId)
                {
                    foreach (var installment in purchase.Installments.Where(i => i.Status == CreditCardInstallmentStatus.Active)) installment.AssignInvoice(home.Id);
                    rehomed++;
                    return;
                }
                if (posting.AppliedAmount == movement.Amount && posting.AppliedDate == movement.Date) { unchanged++; return; }
                // Fatura já fechada oficialmente (com o total do banco) é imutável: mudanças de origem depois disso não a alteram.
                var current = purchase.Installments.Select(i => i.InvoiceId).FirstOrDefault(id => id != null);
                if (current is { } currentId && invoices.Values.Any(i => i.Id == currentId && i.OfficialVersion > 0)) { unchanged++; return; }
                var invoice = InvoiceFor(card, link, movement.Date, t.BillId);
                if (invoice is null) { unchanged++; return; }
                purchase.UpdateSchedule(purchase.CategoryId, movement.Description, movement.Date, movement.Amount, 1, 0, null, userId, now);
                foreach (var installment in purchase.Installments.Where(i => i.Status == CreditCardInstallmentStatus.Active)) installment.AssignInvoice(invoice.Id);
                posting.Resnapshot(movement.Amount, movement.Date, now);
                updated++;
                return;
            }
            if (posting.State == PluggyPostingState.Applied) { unchanged++; return; }

            var target = InvoiceFor(card, link, movement.Date, t.BillId);
            if (target is null) { ToReview(posting, "InvoiceClosed"); return; }
            if ((ValidCategory(posting, CategoryType.Expense) ?? FallbackCategory()) is not { } categoryId) { ToReview(posting, "CategoryRequired"); return; }
            var newPurchase = FinancialCreditCardPurchase.CreateImported(workspaceId, card.Id, categoryId, movement.Description, movement.Date, movement.Amount, userId, now, OperationKindFor(t, card.Id));
            foreach (var installment in newPurchase.Installments) installment.AssignInvoice(target.Id);
            db.FinancialCreditCardPurchases.Add(newPurchase);
            posting.ApplyCardPurchase(newPurchase.Id, movement.Amount, movement.Date, now);
            created++;
        }

        private IReadOnlySet<string>? financingSeries;

        /// <summary>
        /// Natureza da compra importada: financiamento de fatura só com a evidência da própria série (parcelas estruturadas + categoria "Credit card payment" + cronograma de valor idêntico em pelo menos
        /// duas parcelas). Candidata sem confirmação continua compra comum. Nunca pela descrição sozinha, e registros já aplicados não são reclassificados (este ponto só roda na criação).
        /// </summary>
        private CreditCardOperationKind OperationKindFor(PluggyImportedTransaction t, Guid cardId)
        {
            financingSeries ??= InvoiceFinancingEvidence.ConfirmedSeries(imported.Values
                .Where(r => linkOfImported.TryGetValue(r.Id, out var l) && l.Kind == PluggyLinkedAccountKind.Card && l.CreditCardId is not null)
                .Select(r => FinancingObservation.FromCardDebit(linkOfImported[r.Id].CreditCardId!.Value, r)).OfType<FinancingObservation>());
            return FinancingObservation.FromCardDebit(cardId, t) is { } observation && InvoiceFinancingEvidence.IsFinancing(observation, financingSeries)
                ? CreditCardOperationKind.InvoiceFinancing : CreditCardOperationKind.Normal;
        }

        /// <summary>Fatura do cartão para a data da compra (pelo calendário do cartão). Nula se a fatura já foi fechada oficialmente (importada por extrato): não se acrescenta nada a ela.</summary>
        private FinancialCreditCardInvoice? InvoiceFor(FinancialCreditCard card, PluggyAccountLink link, DateOnly date, string? billId)
        {
            // Preferência: a fatura real do banco (fechamento e vencimento informados pela Pluggy para a compra). Sem ela, o calendário do cartão.
            var cycle = billId is not null && bills.GetValueOrDefault(link.Id)?.GetValueOrDefault(billId) is { ClosingDate: { } closing, DueDate: { } due }
                ? new CreditCardInvoiceCalendar(closing.AddMonths(-1).AddDays(1), closing, due, due.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture))
                : CreditCardInvoiceCalendarCalculator.ForInstallment(date, 1, card.ClosingDay, card.DueDay);
            if (!invoices.TryGetValue((card.Id, cycle.ClosingDate), out var invoice))
            {
                invoice = FinancialCreditCardInvoice.Create(workspaceId, card.Id, cycle.Competence, cycle.CycleStartDate, cycle.ClosingDate, cycle.DueDate, now);
                db.FinancialCreditCardInvoices.Add(invoice);
                invoices[(card.Id, cycle.ClosingDate)] = invoice;
            }
            return invoice.OfficialVersion > 0 ? null : invoice;
        }

        /// <summary>Categoria local "Outros" já existente e disponível, se houver. A integração nunca cria nem reativa categorias.</summary>
        private Guid? FallbackCategory()
        {
            if (fallbackCategoryId is { } known) return known;
            var existing = categories.FirstOrDefault(c => c.Type == CategoryType.Expense && !c.IsSubcategory && c.IsAvailable
                && PluggyFinancialMapper.Normalize(c.Name) == PluggyFinancialMapper.Normalize(FallbackCategoryName));
            return existing is null ? null : (fallbackCategoryId = existing.Id);
        }

        // ---- Pares: transferências e pagamentos de fatura -----------------------------------------------------------------

        private void ApplyTransfers(Pairs pairs, Dictionary<Guid, PluggyAccountLink> linkOf)
        {
            foreach (var (debitId, creditId) in pairs.Transfers)
            {
                var debit = decisions[debitId]; var credit = decisions[creditId];
                var details = TransferDetails.TryCreate(linkOf[debitId].FinancialAccountId, linkOf[creditId].FinancialAccountId, debit.Amount, debit.Date, debit.Description, today, out _);
                var debitPosting = postings[debitId]; var creditPosting = postings[creditId];
                if (details is null) { ToReview(debitPosting, "TransferInvalid"); ToReview(creditPosting, "TransferInvalid"); continue; }
                var transfer = FinancialTransfer.Create(workspaceId, details, userId, now);
                db.FinancialTransfers.Add(transfer);
                // Se uma das pontas (ou as duas) já tinha virado receita/despesa, cancela o lançamento: a transferência o substitui, sem somar de novo. O lançamento
                // cancelado permanece no histórico; só o rastro deixa de apontar para ele.
                foreach (var p in new[] { debitPosting, creditPosting })
                    if (p.FinancialTransactionId is { } id) CancelCore(id);
                var origin = forcedTransfers.Contains((debitId, creditId)) ? PluggyLinkOrigin.UserConfirmed : PluggyLinkOrigin.Inferred;
                var ruleVersion = imported[debitId].PixEndToEndFingerprint is not null ? PixReferenceRuleVersion : PluggyTransferEligibility.RuleVersion;
                debitPosting.ApplyTransfer(transfer.Id, creditPosting.Id, debit.Amount, debit.Date, now, origin, ruleVersion, userId);
                creditPosting.ApplyTransfer(transfer.Id, debitPosting.Id, credit.Amount, credit.Date, now, origin, ruleVersion, userId);
                transfersPaired++; created++;
            }
        }

        private async Task ApplyBillPaymentsAsync(Pairs pairs, Dictionary<Guid, PluggyAccountLink> linkOf, CancellationToken ct)
        {
            // Evidência 1: crédito de pagamento no cartão casado com o débito bancário (valor exato, data próxima, correspondência única).
            foreach (var (cardId, bankId) in pairs.Bills)
            {
                var cardPosting = postings[cardId]; var bankPosting = postings[bankId];
                var bank = decisions[bankId];
                var (invoice, problem) = await ResolvePayableInvoiceAsync(linkOf[cardId].CreditCardId!.Value, bank.Date, bank.Amount, ct);
                if (invoice is null)
                {
                    var reason = problem ?? "NoInvoiceForPayment";
                    ToReview(cardPosting, reason); ToReview(bankPosting, reason);
                    continue;
                }
                await RecordInvoicePaymentAsync(bankPosting, linkOf[bankId], invoice, bank, cardPosting, ct);
            }

            // Evidência 2: payments[] da própria fatura do banco. A fatura é conhecida (a do pagamento), então só é preciso caber no saldo dela.
            foreach (var (paymentId, bankId) in pairs.BillEvidence)
            {
                var evidence = billPaymentById[paymentId]; var bill = billById[evidence.BillId];
                var cardLink = links[bill.AccountLinkId]; var bankPosting = postings[bankId]; var bank = decisions[bankId];
                if (bill.ClosingDate is not { } closing || !invoices.TryGetValue((cardLink.CreditCardId!.Value, closing), out var invoice) || invoice.InstitutionTotal is not { } bankTotal)
                { ToReview(bankPosting, "NoInvoiceForPayment"); continue; }
                var remaining = bankTotal - await FinancialCreditCardInvoiceTotals.PaidAsync(db, workspaceId, invoice.Id, ct);
                if (bank.Amount > remaining) { ToReview(bankPosting, "PaymentExceedsInvoice"); continue; }
                await RecordInvoicePaymentAsync(bankPosting, linkOf[bankId], invoice, bank, null, ct);
            }
        }

        /// <summary>
        /// Registra a liquidação: a saída bancária deixa de ser despesa simples e passa a ser pagamento da fatura (saída de caixa, sem consumo),
        /// preservando o dinheiro que saiu. Parcial é permitido; não depende da conciliação das compras.
        /// </summary>
        private async Task RecordInvoicePaymentAsync(PluggyPosting bankPosting, PluggyAccountLink bankLink, FinancialCreditCardInvoice invoice, PluggyMovement bank, PluggyPosting? cardPosting, CancellationToken ct)
        {
            if (bankPosting.FinancialTransactionId is { } previous) CancelCore(previous); // era despesa simples: o pagamento da fatura a substitui
            var transaction = FinancialTransaction.CreateInvoicePayment(workspaceId, bankLink.FinancialAccountId!.Value, $"Pagamento de fatura {invoice.Competence}", bank.Amount, bank.Date, userId, now);
            var payment = FinancialCreditCardInvoicePayment.Create(workspaceId, invoice.Id, bankLink.FinancialAccountId.Value, transaction.Id, OperationId(bankPosting.ImportedTransactionId), bank.Date, bank.Amount, userId, now);
            db.FinancialTransactions.Add(transaction); db.FinancialCreditCardInvoicePayments.Add(payment);
            coreTransactions[transaction.Id] = transaction; corePayments[payment.Id] = payment;
            bankPosting.ApplyBillPayment(transaction.Id, payment.Id, cardPosting?.Id, bank.Amount, bank.Date, now);
            if (cardPosting is not null) { cardPosting.Cover(bankPosting.Id, now); covered++; }
            billsPaired++; created++;
            await db.SaveChangesAsync(ct); // o saldo pago da fatura precisa refletir este pagamento antes do próximo
        }

        /// <summary>
        /// Fatura que o pagamento quita, só quando inequívoca. Considera faturas fechadas pela instituição (total bancário preservado) já vencidas
        /// para pagamento (fechamento até a data do pagamento) com saldo a pagar suficiente: exatamente uma que feche o valor, ou uma única candidata
        /// (pagamento parcial). Mais de uma opção = ambíguo (revisão); nenhuma = sem fatura.
        /// </summary>
        private async Task<(FinancialCreditCardInvoice? Invoice, string? Problem)> ResolvePayableInvoiceAsync(Guid cardId, DateOnly paymentDate, decimal amount, CancellationToken ct)
        {
            var candidates = new List<(FinancialCreditCardInvoice Invoice, decimal Remaining, bool Evidence)>();
            foreach (var invoice in invoices.Where(i => i.Key.Card == cardId && i.Value.InstitutionTotal is not null && i.Value.ClosingDate <= paymentDate).Select(i => i.Value))
            {
                var remaining = invoice.InstitutionTotal!.Value - await FinancialCreditCardInvoiceTotals.PaidAsync(db, workspaceId, invoice.Id, ct);
                if (remaining < amount || remaining <= 0m) continue;
                var reported = ReportedPayments(cardId, invoice);
                var evidence = reported.Any(p => p.Amount == amount && Math.Abs(p.PaymentDate.DayNumber - paymentDate.DayNumber) <= BillEvidenceToleranceDays);
                // O banco já informa a fatura como paga por outros pagamentos e nenhum deles é este: ela não é candidata a receber mais um.
                if (!evidence && reported.Count > 0 && reported.Sum(p => p.Amount) >= invoice.InstitutionTotal.Value) continue;
                candidates.Add((invoice, remaining, evidence));
            }
            // Referência estruturada primeiro: o pagamento aparece em payments[] de exatamente uma fatura.
            var proven = candidates.Where(c => c.Evidence).ToList();
            if (proven.Count == 1) return (proven[0].Invoice, null);
            if (proven.Count > 1) return (null, "AmbiguousInvoiceForPayment");
            var exact = candidates.Where(c => c.Remaining == amount).ToList();
            if (exact.Count == 1) return (exact[0].Invoice, null);
            if (exact.Count > 1) return (null, "AmbiguousInvoiceForPayment");
            return candidates.Count switch { 1 => (candidates[0].Invoice, null), 0 => (null, null), _ => (null, "AmbiguousInvoiceForPayment") };
        }

        /// <summary>Identificador estável do ajuste: "pluggy:{id}" na primeira vez; se já existir (cancelado por mudança na origem), "pluggy:{id}:v2", ":v3"...</summary>
        private string NextAdjustmentExternalId(Guid cardId, Guid transactionId)
        {
            var baseId = "pluggy:" + transactionId.ToString("N");
            var candidate = baseId;
            for (var version = 2; usedAdjustmentExternalIds.Contains((cardId, candidate)); version++) candidate = baseId + ":v" + version;
            return candidate;
        }

        private List<PluggyCardBillPayment> ReportedPayments(Guid cardId, FinancialCreditCardInvoice invoice)
        {
            var link = links.Values.FirstOrDefault(l => l.CreditCardId == cardId);
            var bill = link is not null && bills.TryGetValue(link.Id, out var linkBills) ? linkBills.Values.FirstOrDefault(b => b.ClosingDate == invoice.ClosingDate) : null;
            return bill is not null && billPayments.TryGetValue(bill.Id, out var list) ? list : [];
        }

        /// <summary>
        /// Estorno, devolução ou cashback no cartão: crédito da fatura em que aparece (reduz a obrigação e, com a categoria da compra, o consumo da
        /// categoria). Só com referência estruturada à fatura do banco; nunca é receita e não se duplica em reprocessamento (identificador externo estável).
        /// </summary>
        private void ApplyCardCredit(PluggyImportedTransaction t, PluggyAccountLink link, PluggyMovement movement, PluggyPosting posting)
        {
            var card = cards[link.CreditCardId!.Value];
            if (posting.State == PluggyPostingState.Applied && posting.CreditCardInvoiceAdjustmentId is { } adjustmentId)
            {
                if (!adjustments.TryGetValue(adjustmentId, out var current)) { unchanged++; return; }
                if (current.Status == FinancialCreditCardInvoiceAdjustmentStatus.Cancelled) { posting.Ignore("UserCancelled", null, now); return; }
                if (posting.AppliedAmount == movement.Amount && posting.AppliedDate == movement.Date) { unchanged++; return; }
                if (invoices.Values.Any(i => i.Id == current.InvoiceId && i.OfficialVersion > 0)) { unchanged++; return; }
                // A origem mudou: o ajuste não é editável, então este é cancelado e recriado com o valor atual.
                current.Cancel(userId, now);
                posting.Review("SourceChanged", now);
            }
            else if (posting.State == PluggyPostingState.Applied) { unchanged++; return; }

            if (t.BillId is null || bills.GetValueOrDefault(link.Id)?.GetValueOrDefault(t.BillId) is not { ClosingDate: not null }) { ToReview(posting, "CreditWithoutBillReference"); return; }
            var invoice = InvoiceFor(card, link, movement.Date, t.BillId);
            if (invoice is null) { ToReview(posting, "InvoiceClosed"); return; }
            var refund = movement.Reason != "CardCashback";
            var categoryId = refund ? FinancialExternalCategoryCatalog.ResolveExisting(t.Category, CategoryType.Expense, categories) : null;
            var description = movement.Description.Length > FinancialCreditCardInvoiceAdjustment.DescriptionMaxLength ? movement.Description[..FinancialCreditCardInvoiceAdjustment.DescriptionMaxLength] : movement.Description;
            var externalId = NextAdjustmentExternalId(card.Id, t.Id);
            var adjustment = FinancialCreditCardInvoiceAdjustment.Create(workspaceId, card.Id, invoice.Id,
                refund ? FinancialCreditCardInvoiceAdjustmentType.Refund : FinancialCreditCardInvoiceAdjustmentType.Credit, FinancialCreditCardInvoiceAdjustmentNature.Credit,
                movement.Date, description, movement.Amount, externalId, categoryId, userId, now);
            usedAdjustmentExternalIds.Add((card.Id, externalId));
            db.FinancialCreditCardInvoiceAdjustments.Add(adjustment);
            adjustments[adjustment.Id] = adjustment;
            posting.ApplyCardCredit(adjustment.Id, movement.Amount, movement.Date, now);
            created++; creditsApplied++;
        }

        // ---- Faturas: fechamento, conciliação e limpeza ---------------------------------------------------------------------

        /// <summary>
        /// Registra o fechamento informado pela instituição: a data de fechamento da fatura do banco chegou e há total. É independente de conciliação e
        /// não cria ajustes: o total bancário é guardado como veio. Fatura só com vencimento (sem fechamento) nunca é considerada fechada.
        /// </summary>
        private void RecordInstitutionClosures()
        {
            foreach (var link in links.Values.Where(l => l.Kind == PluggyLinkedAccountKind.Card && l.CreditCardId != null))
            {
                if (!bills.TryGetValue(link.Id, out var linkBills)) continue;
                var cardId = link.CreditCardId!.Value;
                foreach (var bill in linkBills.Values.Where(b => b.ClosingDate is { } c && c <= today && b.DueDate is not null && b.TotalAmount is not null
                    && string.Equals(b.Currency ?? "BRL", "BRL", StringComparison.OrdinalIgnoreCase)))
                {
                    // O total bancário exato fica em pluggy_card_bills (4 casas). Na fatura vai o valor em centavos; saldo credor (negativo) não é obrigação.
                    var total = Math.Max(0m, decimal.Round(bill.TotalAmount!.Value, 2, MidpointRounding.AwayFromZero));
                    var closing = bill.ClosingDate!.Value;
                    if (!invoices.TryGetValue((cardId, closing), out var invoice))
                    {
                        if (total == 0m && (billPayments.GetValueOrDefault(bill.Id)?.Count ?? 0) == 0) continue;
                        var due = bill.DueDate!.Value;
                        invoice = FinancialCreditCardInvoice.Create(workspaceId, cardId, due.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), closing.AddMonths(-1).AddDays(1), closing, due, now);
                        db.FinancialCreditCardInvoices.Add(invoice);
                        invoices[(cardId, closing)] = invoice;
                    }
                    var previous = invoice.InstitutionTotal;
                    invoice.RecordInstitutionClosure(total, "Pluggy", now);
                    if (previous != total) closuresRecorded++;
                }
            }
        }

        /// <summary>
        /// Remove faturas calculadas por calendário que ficaram sem nenhum componente depois de as compras irem para a fatura real do banco. Só
        /// remove o que não tem parcela, ajuste, pagamento, consolidação nem conciliação, não é oficial e não é fechada pela instituição.
        /// </summary>
        private async Task RemoveStaleInvoicesAsync(CancellationToken ct)
        {
            foreach (var link in links.Values.Where(l => l.Kind == PluggyLinkedAccountKind.Card && l.CreditCardId != null))
            {
                var cardId = link.CreditCardId!.Value;
                var bankClosings = bills.GetValueOrDefault(link.Id)?.Values.Where(b => b.ClosingDate is not null).Select(b => b.ClosingDate!.Value).ToHashSet();
                if (bankClosings is null || bankClosings.Count == 0) continue;
                foreach (var invoice in invoices.Where(i => i.Key.Card == cardId).Select(i => i.Value).ToList())
                {
                    if (bankClosings.Contains(invoice.ClosingDate) || invoice.OfficialVersion > 0 || invoice.IsClosedByInstitution) continue;
                    var id = invoice.Id;
                    var referenced = await db.FinancialCreditCardInstallments.AnyAsync(i => i.InvoiceId == id, ct)
                        || await db.FinancialCreditCardImportedInstallments.AnyAsync(i => i.InvoiceId == id, ct)
                        || await db.FinancialCreditCardInvoiceAdjustments.AnyAsync(a => a.InvoiceId == id, ct)
                        || await db.FinancialCreditCardInvoicePayments.AnyAsync(p => p.InvoiceId == id, ct)
                        || await db.FinancialCreditCardInvoiceConsolidations.AnyAsync(c => c.InvoiceId == id, ct)
                        || await db.FinancialPlannedInvoiceReconciliations.AnyAsync(r => r.CreditCardInvoiceId == id, ct);
                    if (referenced) continue;
                    db.FinancialCreditCardInvoices.Remove(invoice);
                    invoices.Remove((cardId, invoice.ClosingDate));
                    staleInvoicesRemoved++;
                }
            }
        }

        /// <summary>
        /// Conciliação por fatura, independente do fechamento e do pagamento: o total bancário (preservado) × o que o Saldo360 importou (compras,
        /// encargos e créditos). Pendentes/em revisão da fatura ou histórico que não a cobre inteira = incompleta; sem isso, igual = conciliada,
        /// diferente = divergente. A diferença só é registrada: nunca é compensada com ajuste.
        /// </summary>
        private async Task EvaluateBillsAsync(CancellationToken ct)
        {
            foreach (var link in links.Values.Where(l => l.Kind == PluggyLinkedAccountKind.Card && l.CreditCardId != null))
            {
                if (!bills.TryGetValue(link.Id, out var linkBills)) continue;
                var cardId = link.CreditCardId!.Value;
                var linkTransactions = imported.Values.Where(t => t.ConnectionId == link.ConnectionId && t.PluggyAccountId == link.PluggyAccountId).ToList();
                var earliest = linkTransactions.Where(t => t.Date is not null).Select(t => PluggyFinancialMapper.BusinessDate(t.Date!.Value)).DefaultIfEmpty().Min();
                foreach (var bill in linkBills.Values)
                {
                    billsEvaluated++;
                    if (bill.ClosingDate is not { } closing || closing > today || bill.TotalAmount is not { } bankTotal)
                    { bill.SetReconciliation(PluggyBillReconciliation.NotVerified, "Open", null, now); continue; }
                    var invoice = invoices.GetValueOrDefault((cardId, closing));
                    var components = invoice is null ? 0m : await FinancialCreditCardInvoiceTotals.TotalAsync(db, workspaceId, invoice.Id, ct);
                    // Evidência de pagamento sem saída bancária (ou ambígua) é assunto do pagamento, não da composição da fatura: não a torna incompleta.
                    var openItems = linkTransactions.Any(t => t.BillId == bill.PluggyBillId && postings.TryGetValue(t.Id, out var p)
                        && (p.State == PluggyPostingState.WaitingPosted || (p.State == PluggyPostingState.NeedsReview && !PaymentReasons.Contains(p.Reason ?? string.Empty))));
                    var cycleStart = PluggyFinancialMapper.BillCycleStart(closing);
                    var (state, reason) =
                        openItems ? (PluggyBillReconciliation.Incomplete, "OpenItems")
                        : earliest != default && earliest > cycleStart || link.ImportFrom is { } from && from > cycleStart ? (PluggyBillReconciliation.Incomplete, "MissingHistory")
                        : invoice is null && bankTotal > 0m ? (PluggyBillReconciliation.Incomplete, "NoImportedItems")
                        : decimal.Round(bankTotal, 2, MidpointRounding.AwayFromZero) == components ? (PluggyBillReconciliation.Reconciled, null)
                        : (PluggyBillReconciliation.Divergent, "TotalMismatch");
                    bill.SetReconciliation(state, reason, components, now);
                }
            }
        }

        // ---- Referência de saldo (âncora) ----------------------------------------------------------------------------------

        /// <summary>
        /// Guarda o saldo observado de cada conta bancária integrada como referência (âncora) e deriva o saldo no início do intervalo coberto por
        /// movimentos consistentes: observado menos os movimentos do intervalo. O intervalo começa depois do último movimento postado que ficou fora
        /// (em revisão, ou ignorado sem outro registro do mesmo valor); pendentes não entram. Não cria lançamento nem ajuste e não toca o saldo inicial manual, que prevalece.
        /// </summary>
        private async Task UpdateBalanceAnchorsAsync(CancellationToken ct)
        {
            var replaced = await Saldo360.Infrastructure.Accounts.ReplacedIgnoredMovementReader.LoadAsync(db, workspaceId, ct);
            foreach (var link in links.Values.Where(l => l.Kind == PluggyLinkedAccountKind.Bank && l.FinancialAccountId != null))
            {
                if (link.ObservedBalance is not { } observed || link.ObservedAt is not { } observedRaw) continue;
                // O PostgreSQL guarda microssegundos; sem normalizar, o instante em memória (100 ns) pareceria sempre diferente do gravado.
                var observedAt = new DateTimeOffset(observedRaw.UtcTicks / 10 * 10, TimeSpan.Zero);
                var accountId = link.FinancialAccountId!.Value;
                var asOf = BusinessCalendar.Today(observedAt);
                var kind = link.PluggySubtype is "CHECKING_ACCOUNT" or "SAVINGS_ACCOUNT" || string.Equals(link.PluggyType, "BANK", StringComparison.OrdinalIgnoreCase)
                    ? BalanceAnchorKind.CurrentBalance : BalanceAnchorKind.Unknown;
                var cents = PluggyFinancialMapper.ExactCents(observed);

                var current = await db.FinancialAccountBalanceAnchors.SingleOrDefaultAsync(a => a.AccountId == accountId && a.IsCurrent, ct);
                if (current is null || current.ObservedAt != observedAt || current.Amount != (cents ?? observed))
                {
                    current?.Supersede();
                    await db.SaveChangesAsync(ct); // libera o índice de "vigente" antes de criar a nova referência
                    current = FinancialAccountBalanceAnchor.Create(workspaceId, accountId, cents ?? observed, observedAt, asOf, kind, "Pluggy", link.Id, now);
                    db.FinancialAccountBalanceAnchors.Add(current);
                }

                string? unusable =
                    cents is null ? "BalancePrecision"
                    : link.Status != PluggyAccountLinkStatus.Active ? "ConnectionNotActive"
                    : link.LastSyncedAt is null ? "NeverSyncedCompletely"
                    : kind == BalanceAnchorKind.Unknown ? "BalanceNatureUnknown"
                    // Saldo positivo com cheque especial em uso é incoerente: a natureza do saldo (contábil × disponível) não está clara.
                    : observed > 0m && link.OverdraftUsedLimit is > 0m ? "BalanceNatureAmbiguous"
                    : null;
                var applied = postings.Values.Where(p => p.AccountLinkId == link.Id && p.State == PluggyPostingState.Applied && p.AppliedDate != null).Select(p => p.AppliedDate!.Value).ToList();
                var start = link.ImportFrom ?? (applied.Count > 0 ? applied.Min() : (DateOnly?)null);
                if (unusable is null && start is null) unusable = "NoImportedHistory";
                if (unusable is not null) { current.Derive(BalanceAnchorReliability.Unreliable, unusable, null, null); anchorsUpdated++; continue; }

                // Movimento postado que o Saldo360 não contabiliza (revisão ou ignorado) limita o histórico calculável até a sua data.
                var excluded = imported.Values.Where(t => t.ConnectionId == link.ConnectionId && t.PluggyAccountId == link.PluggyAccountId && t.Status == PluggyTransactionStatus.Posted && t.Date != null
                    && postings.TryGetValue(t.Id, out var p) && (p.State == PluggyPostingState.NeedsReview || (p.State == PluggyPostingState.Ignored && p.Reason != "BeforeImportFrom" && !replaced.Contains(t.Id))))
                    .Select(t => PluggyFinancialMapper.BusinessDate(t.Date!.Value)).ToList();
                var reference = excluded.Count == 0 ? start!.Value : excluded.Max().AddDays(1) > start!.Value ? excluded.Max().AddDays(1) : start.Value;

                var from = reference; var through = asOf;
                var rows = await db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && t.AccountId == accountId && !t.IsCancelled && t.TransactionDate >= from && t.TransactionDate <= through)
                    .GroupBy(t => t.Type).Select(g => new { g.Key, Sum = g.Sum(x => x.Amount) }).ToListAsync(ct);
                var transferIn = await db.FinancialTransfers.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.DestinationAccountId == accountId && t.TransferDate >= from && t.TransferDate <= through).SumAsync(t => (decimal?)t.Amount, ct) ?? 0m;
                var transferOut = await db.FinancialTransfers.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.SourceAccountId == accountId && t.TransferDate >= from && t.TransferDate <= through).SumAsync(t => (decimal?)t.Amount, ct) ?? 0m;
                var income = rows.Where(r => r.Key == CategoryType.Income).Sum(r => r.Sum); var expense = rows.Where(r => r.Key == CategoryType.Expense).Sum(r => r.Sum);
                var opening = FinancialBalanceCalculator.ApplyMovements(cents!.Value, -income, -expense, -transferIn, -transferOut);
                current.Derive(reference > start.Value ? BalanceAnchorReliability.Provisional : BalanceAnchorReliability.Reliable,
                    reference > start.Value ? "ExcludedMovementsLimitHistory" : null, opening, reference);
                anchorsUpdated++;
            }
        }

        private static Guid OperationId(Guid importedTransactionId)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes("pluggy-bill-payment:" + importedTransactionId.ToString("N")));
            return new Guid(hash.AsSpan(0, 16));
        }
    }
}
