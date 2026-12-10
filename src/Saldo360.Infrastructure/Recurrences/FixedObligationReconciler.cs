using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Recurrences;
using Saldo360.Domain.Pluggy;
using Saldo360.Domain.Recurrences;
using Saldo360.Domain.Transactions;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Recurrences;

/// <summary>
/// Concilia obrigações mensais com movimentações Pluggy JÁ importadas. Grava a linha de vínculo e pode herdar a categoria da obrigação no débito automático.
/// Não cria movimentações nem altera valor, data ou saldo. Idempotente (uma obrigação e uma movimentação já vinculadas ficam de fora); vínculo confirmado nunca é trocado.
/// </summary>
internal static class FixedObligationReconciler
{
    public const int LookbackDays = 95;

    public static async Task<int> ReconcileAsync(Saldo360DbContext db, Guid workspaceId, DateOnly today, DateTimeOffset now, CancellationToken ct, AutomaticDebitSettlementOptions? options = null)
    {
        options ??= new();
        var from = today.AddDays(-LookbackDays); var through = today.AddDays(35);
        var obligations = (await FixedObligationReader.LoadAsync(db, workspaceId, from, through, today, ct)).Where(o => o.Situation != ObligationSituation.Realized).ToList();
        var plain = await PlainPlannedObligationsAsync(db, workspaceId, from, through, obligations.Select(o => o.StableId).ToHashSet(), ct);
        if (obligations.Count == 0 && plain.Count == 0) return 0;
        var linked = db.FinancialObligationSettlements.Where(s => s.WorkspaceId == workspaceId && s.RemovedAt == null).Select(s => s.FinancialTransactionId);
        var candidates = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.Origin == FinancialTransactionOrigin.PluggyImport && t.PlannedTransactionId == null
                && t.TransactionDate >= from.AddDays(-options.CandidateDaysAfter) && t.TransactionDate <= through.AddDays(options.CandidateDaysBefore) && !linked.Contains(t.Id))
            .Select(t => new SettlementCandidate(t.Id, t.AccountId, t.Type, t.Description, t.Amount, t.TransactionDate)).ToListAsync(ct);
        // Vínculo bancário persistido (PROJ-05): a transação que informou o valor, agora efetivada, quita a obrigação (evidência mais forte que descrição + valor). Sem nova despesa:
        // a movimentação já existe; só a linha de vínculo é gravada.
        var byLink = await LinkedSettlementsAsync(db, workspaceId, obligations, candidates, ct);
        var linkedObligations = byLink.Select(p => p.Obligation.StableId).ToHashSet(); var linkedTransactions = byLink.Select(p => p.Transaction.Id).ToHashSet();
        // Histórico da própria série bancária (movimentações já importadas, vinculadas ou não): só evidência, nunca é alterado.
        var historyFrom = from.AddMonths(-13);
        var history = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.Origin == FinancialTransactionOrigin.PluggyImport && t.TransactionDate >= historyFrom && t.TransactionDate <= through)
            .Select(t => new SettlementCandidate(t.Id, t.AccountId, t.Type, t.Description, t.Amount, t.TransactionDate)).ToListAsync(ct);
        var pairs = byLink.Concat(FixedObligationMatcher.UniquePairs(obligations.Where(o => !linkedObligations.Contains(o.StableId)).ToList(), candidates.Where(c => !linkedTransactions.Contains(c.Id)).ToList(), history, options)).ToList();
        if (plain.Count > 0)
        {
            // Previsões avulsas: depois das obrigações fixas e só com evidência forte (identificador estável ou série já conciliada). Uma movimentação quita uma única obrigação.
            var used = pairs.Select(p => p.Transaction.Id).ToHashSet();
            var evidence = await ReconciledSeriesEvidenceAsync(db, workspaceId, ct);
            pairs.AddRange(FixedObligationMatcher.UniquePlainPairs(plain, candidates.Where(c => !used.Contains(c.Id)).ToList(), evidence));
        }
        if (pairs.Count > 0)
        {
            // Vínculo desfeito pelo usuário: o mesmo par (obrigação, movimentação) nunca volta automaticamente.
            var rejected = await db.FinancialObligationSettlements.AsNoTracking()
                .Where(s => s.WorkspaceId == workspaceId && s.RemovedAt != null)
                .Select(s => new { s.PlannedTransactionId, s.RecurrenceId, s.Competence, s.FinancialTransactionId }).ToListAsync(ct);
            pairs.RemoveAll(p => rejected.Any(r => r.FinancialTransactionId == p.Transaction.Id && (p.Obligation.PlannedTransactionId is { } plannedId
                ? r.PlannedTransactionId == plannedId
                : r.PlannedTransactionId == null && r.RecurrenceId == p.Obligation.RecurrenceId && r.Competence == p.Obligation.Competence)));
        }
        foreach (var (o, t) in pairs)
            db.FinancialObligationSettlements.Add(FinancialObligationSettlement.Create(workspaceId, o.RecurrenceId, o.Competence, o.PlannedTransactionId, t.Id, SettlementOrigin.Auto, now));
        if (pairs.Count == 0) return 0;
        var automaticDebits = pairs.Where(p => FixedObligationMatcher.MatchesVariableAutomaticDebit(p.Obligation, p.Transaction, options)).ToList();
        if (automaticDebits.Count > 0)
            await InheritCategoriesAsync(db, workspaceId, automaticDebits, now, ct);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (automaticDebits.Count == 0)
        {
            // Concorrência (outra passada vinculou antes): descarta as linhas pendentes; a próxima execução reavalia.
            foreach (var entry in db.ChangeTracker.Entries<FinancialObligationSettlement>().Where(e => e.State == EntityState.Added).ToList()) entry.State = EntityState.Detached;
            return 0;
        }
        return pairs.Count;
    }

    private static async Task InheritCategoriesAsync(Saldo360DbContext db, Guid workspaceId,
        IReadOnlyList<(FixedObligation Obligation, SettlementCandidate Transaction)> pairs, DateTimeOffset now, CancellationToken ct)
    {
        var ids = pairs.Select(p => p.Transaction.Id).ToList();
        var transactions = await db.FinancialTransactions
            .Where(t => t.WorkspaceId == workspaceId && ids.Contains(t.Id) && t.CategoryId == null)
            .ToDictionaryAsync(t => t.Id, ct);
        if (transactions.Count == 0) return;

        var postings = await db.PluggyPostings.Where(p => p.WorkspaceId == workspaceId && p.State == PluggyPostingState.Applied
                && p.Kind == PluggyPostingKind.BankMovement && p.FinancialTransactionId != null && ids.Contains(p.FinancialTransactionId.Value))
            .ToDictionaryAsync(p => p.FinancialTransactionId!.Value, ct);

        foreach (var (obligation, payment) in pairs)
        {
            if (!transactions.TryGetValue(payment.Id, out var transaction)) continue;
            postings.TryGetValue(payment.Id, out var posting);
            if (posting?.CategorySource == PluggyCategorySource.User || !transaction.InheritSettlementCategory(obligation.CategoryId)) continue;
            posting?.RecordClassification(obligation.CategoryId, PluggyCategorySource.Rule, "rule:settled-automatic-debit:v1",
                "Categoria herdada da obrigação conciliada", false, now);
        }
    }

    /// <summary>
    /// Previsões avulsas de despesa ainda pendentes (mesma regra de pendência da Agenda), sem recorrência nem ocorrência materializada, que o leitor de
    /// obrigações fixas não cobre. Valor = confirmado ou previsto; o vínculo só nasce em <see cref="FixedObligationMatcher.MatchesPlainPlanned"/>.
    /// </summary>
    private static async Task<List<FixedObligation>> PlainPlannedObligationsAsync(Saldo360DbContext db, Guid workspaceId, DateOnly from, DateOnly through,
        IReadOnlySet<Guid> covered, CancellationToken ct)
    {
        var rows = await db.PendingPlanned(workspaceId)
            .Where(p => p.Type == Saldo360.Domain.Categories.CategoryType.Expense && p.DueDate >= from && p.DueDate <= through && p.ExceptionRecurrenceId == null
                && !db.FinancialRecurrenceMaterializations.Any(m => m.WorkspaceId == p.WorkspaceId && m.PlannedTransactionId == p.Id))
            .ToListAsync(ct);
        return rows.Where(p => !covered.Contains(p.Id))
            .Select(p => new FixedObligation(workspaceId, null, null, new DateOnly(p.DueDate.Year, p.DueDate.Month, 1), p.Id, p.AccountId, p.CategoryId, p.Type, p.Nature,
                p.Description, p.EffectiveAmount, false, p.DueDate, ObligationSituation.Planned, false))
            .ToList();
    }

    /// <summary>Parcelas de séries avulsas já vinculadas (automática ou manualmente) a uma movimentação: a descrição bancária que as quitou é a evidência da série.</summary>
    private static async Task<List<ReconciledSeriesEvidence>> ReconciledSeriesEvidenceAsync(Saldo360DbContext db, Guid workspaceId, CancellationToken ct)
    {
        var rows = await (from s in db.FinancialObligationSettlements.AsNoTracking()
                          join p in db.FinancialPlannedTransactions.AsNoTracking() on s.PlannedTransactionId equals (Guid?)p.Id
                          join t in db.FinancialTransactions.AsNoTracking() on s.FinancialTransactionId equals t.Id
                          where s.WorkspaceId == workspaceId && s.RemovedAt == null && p.WorkspaceId == workspaceId && t.WorkspaceId == workspaceId && !t.IsCancelled
                              && t.AccountId == p.AccountId && t.Type == p.Type
                          select new { p.AccountId, p.Type, Planned = p.Description, Bank = t.Description }).ToListAsync(ct);
        return rows.Select(r => new ReconciledSeriesEvidence(r.AccountId, r.Type, FixedObligationMatcher.SeriesKey(r.Planned), FixedObligationMatcher.BankSignature(r.Bank)))
            .Where(e => e.SeriesKey.Length > 0).Distinct().ToList();
    }

    /// <summary>Obrigações com transação bancária de referência cuja movimentação efetivada (postagem aplicada) existe, está livre e é do mesmo tipo e conta: quitação por vínculo.</summary>
    private static async Task<List<(FixedObligation Obligation, SettlementCandidate Transaction)>> LinkedSettlementsAsync(Saldo360DbContext db, Guid workspaceId,
        IReadOnlyList<FixedObligation> obligations, IReadOnlyList<SettlementCandidate> candidates, CancellationToken ct)
    {
        var withSource = obligations.Where(o => o.SourceTransactionId != null && o.RecurrenceId != null).ToList();
        if (withSource.Count == 0) return [];
        var sources = withSource.Select(o => o.SourceTransactionId!.Value).ToList();
        var posted = await db.PluggyPostings.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && sources.Contains(p.ImportedTransactionId) && p.State == PluggyPostingState.Applied && p.Kind == PluggyPostingKind.BankMovement && p.FinancialTransactionId != null)
            .Select(p => new { p.ImportedTransactionId, TransactionId = p.FinancialTransactionId!.Value }).ToListAsync(ct);
        var byTransaction = candidates.ToDictionary(c => c.Id);
        var result = new List<(FixedObligation, SettlementCandidate)>(); var usedTransactions = new HashSet<Guid>();
        foreach (var o in withSource)
        {
            var link = posted.FirstOrDefault(p => p.ImportedTransactionId == o.SourceTransactionId);
            if (link is null || !byTransaction.TryGetValue(link.TransactionId, out var candidate) || candidate.AccountId != o.AccountId || candidate.Type != o.Type || !usedTransactions.Add(candidate.Id)) continue;
            result.Add((o, candidate));
        }
        return result;
    }
}
