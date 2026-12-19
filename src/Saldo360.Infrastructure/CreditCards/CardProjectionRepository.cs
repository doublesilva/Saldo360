using Microsoft.EntityFrameworkCore;
using Saldo360.Application.CreditCards;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.CreditCards;
using Saldo360.Domain.Pluggy;
using Saldo360.Domain.Recurrences;
using Saldo360.Application.Recurrences;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.CreditCards;

/// <summary>
/// Reúne os fatos de cada cartão para o motor de obrigações (T09.4). Somente leitura e sempre no escopo do orçamento. As compras pendentes e as
/// parcelas devolvidas pela instituição são lidas das transações importadas, pela MESMA regra de decisão que as aplica quando forem lançadas
/// (<see cref="PluggyFinancialMapper.Decide"/>), para que uma parcela nunca seja interpretada de um jeito aqui e de outro no lançamento.
/// </summary>
internal sealed class CardProjectionRepository(Saldo360DbContext db, IFinancialCreditCardRepository cards, CardFactsSharing? sharing = null) : ICardProjectionRepository
{
    /// <summary>Leitor para repositórios que já têm o contexto e não recebem o leitor por injeção.</summary>
    internal static CardProjectionRepository Create(Saldo360DbContext db) => new(db, new FinancialCreditCardRepository(db), CardFactsSharing.For(db));
    /// <summary>Cobrança recorrente detectada é projetada até o maior horizonte da projeção consolidada (36 meses) mais um mês de folga; a leitura recorta pelo período pedido. Compras futuras nunca são inventadas.</summary>
    public const int RecurringHorizonMonths = 37;

    /// <summary>Mesmos fatos, mesmo motor: as obrigações que Agenda, saldo projetado e Dashboard consomem.</summary>
    internal static async Task<IReadOnlyList<CardObligationItem>> ReadItemsAsync(Saldo360DbContext db, Guid workspaceId, DateOnly today, CancellationToken ct) =>
        (await Create(db).LoadAsync(workspaceId, today, null, ct)).SelectMany(facts => CardProjectionEngine.Compute(facts, today).Items).ToList();

    public async Task<IReadOnlySet<(Guid CardId, DateOnly Due)>> ScheduledBillsAsync(Guid workspaceId, DateOnly today, CancellationToken ct)
    {
        var debits = await Saldo360.Infrastructure.Calendar.PendingBankReader.LoadDebitsAsync(db, workspaceId, null, today.AddDays(Saldo360.Application.Calendar.CardBillScheduleMatcher.DaysFromDue), today, ct);
        if (debits.Count == 0) return new HashSet<(Guid CardId, DateOnly Due)>();
        var items = (await LoadAsync(workspaceId, today, null, ct)).SelectMany(facts => CardProjectionEngine.Compute(facts, today).Items).ToList();
        var scheduled = await Saldo360.Infrastructure.Calendar.PendingBankReader.ScheduledCardBillsAsync(db, workspaceId, items, debits, ct);
        return scheduled.Values.Select(s => (s.Invoice.CardId, s.Invoice.Due)).ToHashSet();
    }

    /// <summary>Todos os cartões podem vir da janela de reaproveitamento da requisição (<see cref="ICardFactsSharing"/>); um cartão específico sempre é lido do banco.</summary>
    /// <remarks>A provisão de consumo depende de todos os cartões PF (compras novas de cada um abatem a provisão do cartão que a carrega): um cartão específico é lido junto com os demais e filtrado.</remarks>
    public async Task<IReadOnlyList<CardFacts>> LoadAsync(Guid workspaceId, DateOnly today, Guid? onlyCard, CancellationToken ct)
    {
        if (onlyCard is null) return sharing is not null ? await sharing.ReadAsync(workspaceId, today, () => ReadAsync(workspaceId, today, ct)) : await ReadAsync(workspaceId, today, ct);
        return (await ReadAsync(workspaceId, today, ct)).Where(f => f.Card.Id == onlyCard).ToList();
    }

    private async Task<IReadOnlyList<CardFacts>> ReadAsync(Guid workspaceId, DateOnly today, CancellationToken ct) =>
        await WithConsumptionProvisionAsync(workspaceId, today, await ReadCardsAsync(workspaceId, today, ct), ct);

    /// <summary>
    /// Provisão de consumo dos cartões PF (valor da provisão mensal configurada pelo usuário; sem configuração, nada é provisionado). Vai para UM cartão: o pago pela PF com maior gasto
    /// nas faturas dos últimos 3 meses. Em cada competência, a provisão é o valor configurado menos as compras novas (à vista e 1ª parcela) já lançadas ou pendentes nas faturas dessa
    /// competência de todos os cartões PF, para que o mesmo gasto nunca entre duas vezes. Parcelas antigas, assinaturas fixas e financiamento de fatura não abatem a provisão.
    /// </summary>
    private async Task<IReadOnlyList<CardFacts>> WithConsumptionProvisionAsync(Guid workspaceId, DateOnly today, IReadOnlyList<CardFacts> facts, CancellationToken ct)
    {
        var rows = await db.FinancialFoodProvisions.AsNoTracking().Where(r => r.WorkspaceId == workspaceId).ToListAsync(ct);
        if (rows.FirstOrDefault(r => r.Competence == null) is not { } standard) return facts;
        var pfCards = facts.Where(f => f.Card.PayerAccountId is not null && f.Card.PayerScope == nameof(Saldo360.Domain.Accounts.FinancialScope.PF)).ToList();
        var candidates = pfCards.Where(f => !f.Card.IsArchived).ToList();
        if (candidates.Count == 0) return facts;
        var recentFrom = today.AddMonths(-3);
        var carrier = candidates.OrderByDescending(f => f.Invoices.Where(i => i.Due > recentFrom && i.Due <= today).Sum(i => i.ConfirmedTotal ?? i.Composition)).First();

        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        var competences = Enumerable.Range(0, RecurringHorizonMonths + 1).Select(k => currentMonth.AddMonths(k).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var pfCardIds = pfCards.Select(f => f.Card.Id).ToList();
        // Compras novas já lançadas: parcela 1 de compra sem parcelas anteriores; uma transação da Pluggy que é parcela 2+ de uma compra antiga (cada parcela vira compra própria) não conta.
        var spend = (await (from i in db.FinancialCreditCardInstallments.AsNoTracking()
                            join p in db.FinancialCreditCardPurchases.AsNoTracking() on i.PurchaseId equals p.Id
                            join v in db.FinancialCreditCardInvoices.AsNoTracking() on i.InvoiceId equals v.Id
                            where i.WorkspaceId == workspaceId && p.WorkspaceId == workspaceId && pfCardIds.Contains(p.CreditCardId) && competences.Contains(v.Competence)
                               && i.Status == CreditCardInstallmentStatus.Active && p.Status == CreditCardPurchaseStatus.Active && p.OperationKind == CreditCardOperationKind.Normal
                               && p.Nature != Saldo360.Domain.Categories.ExpenseNature.Fixed && i.InstallmentNumber == 1 && p.PreviouslyPaidInstallments == 0
                               && !(from posting in db.PluggyPostings
                                    join t in db.PluggyImportedTransactions on posting.ImportedTransactionId equals t.Id
                                    where posting.CreditCardPurchaseId == p.Id && t.InstallmentNumber > 1
                                    select posting.Id).Any()
                            group i.Amount by v.Competence into g
                            select new { Competence = g.Key, Amount = g.Sum() }).ToListAsync(ct)).ToDictionary(x => x.Competence, x => x.Amount);
        // Compras novas ainda pendentes no banco: entram na competência do ciclo do cartão em que foram feitas.
        foreach (var card in pfCards)
        {
            var schedule = CardCycleSchedule.Resolve(card.Bills, today, card.Card.ClosingDay, card.Card.DueDay);
            var pendingNew = card.Pending.Select(p => (p.Date, p.Amount))
                .Concat(card.Installments.Where(o => !o.InInvoice && o.Number == 1 && !o.Financing).Select(o => (o.Date, o.Amount)));
            foreach (var (date, amount) in pendingNew)
            {
                var competence = schedule.CycleForUnbilled(date, card.Invoices).Competence;
                spend[competence] = spend.GetValueOrDefault(competence) + amount;
            }
        }
        var monthly = rows.Where(r => r.Competence is not null).ToDictionary(r => r.Competence!.Value.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), r => r.MonthlyAmount);
        var provisions = competences.Select(c => new ConsumptionProvisionFact(c, monthly.TryGetValue(c, out var adjusted) ? adjusted : standard.MonthlyAmount, spend.GetValueOrDefault(c))).ToList();
        return facts.Select(f => f.Card.Id == carrier.Card.Id ? f with { Provisions = provisions } : f).ToList();
    }

    private async Task<IReadOnlyList<CardFacts>> ReadCardsAsync(Guid workspaceId, DateOnly today, CancellationToken ct)
    {
        // Cartão arquivado não aparece nas telas, mas as obrigações dele continuam valendo (fatura a pagar, parcelas conhecidas).
        var dtos = (await cards.ListAsync(workspaceId, true, ct)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (dtos.Count == 0) return [];
        var cardIds = dtos.Select(c => c.Id).ToList();
        var accounts = await db.FinancialAccounts.AsNoTracking().Where(a => a.WorkspaceId == workspaceId)
            .Select(a => new { a.Id, a.Name, a.Scope, a.IsPrimary }).ToDictionaryAsync(a => a.Id, ct);
        var links = await db.PluggyAccountLinks.AsNoTracking()
            .Where(l => l.WorkspaceId == workspaceId && l.Kind == PluggyLinkedAccountKind.Card && l.CreditCardId != null && cardIds.Contains(l.CreditCardId.Value)).ToListAsync(ct);
        var linkByCard = links.ToDictionary(l => l.CreditCardId!.Value);
        var linkIds = links.Select(l => l.Id).ToList();

        var bills = linkIds.Count == 0 ? [] : await db.PluggyCardBills.AsNoTracking().Where(b => b.WorkspaceId == workspaceId && linkIds.Contains(b.AccountLinkId)).ToListAsync(ct);
        var billIds = bills.Select(b => b.Id).ToList();
        var billPaid = await FinancialCreditCardInvoiceTotals.ReportedPaymentsAsync(db, workspaceId, billIds, today, ct);

        var invoices = await db.FinancialCreditCardInvoices.AsNoTracking().Where(i => i.WorkspaceId == workspaceId && cardIds.Contains(i.CreditCardId)).ToListAsync(ct);
        var invoiceIds = invoices.Select(i => i.Id).ToList();
        var installments = (await (from i in db.FinancialCreditCardInstallments.AsNoTracking()
                                   join p in db.FinancialCreditCardPurchases.AsNoTracking() on i.PurchaseId equals p.Id
                                   where i.WorkspaceId == workspaceId && p.WorkspaceId == workspaceId && i.InvoiceId != null && invoiceIds.Contains(i.InvoiceId.Value)
                                      && i.Status == CreditCardInstallmentStatus.Active && p.Status == CreditCardPurchaseStatus.Active
                                   group i.Amount by i.InvoiceId!.Value into g
                                   select new { Id = g.Key, Amount = g.Sum() }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Amount);
        // Financiamento de saldo de fatura já lançado: é consumo da competência (já está na soma acima); aqui só se destaca quanto do total é prestação de financiamento.
        var financedByInvoice = (await (from i in db.FinancialCreditCardInstallments.AsNoTracking()
                                        join p in db.FinancialCreditCardPurchases.AsNoTracking() on i.PurchaseId equals p.Id
                                        where i.WorkspaceId == workspaceId && p.WorkspaceId == workspaceId && i.InvoiceId != null && invoiceIds.Contains(i.InvoiceId.Value)
                                           && i.Status == CreditCardInstallmentStatus.Active && p.Status == CreditCardPurchaseStatus.Active && p.OperationKind == CreditCardOperationKind.InvoiceFinancing
                                        group i.Amount by i.InvoiceId!.Value into g
                                        select new { Id = g.Key, Amount = g.Sum() }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Amount);
        // Pix pago com o cartão cuja despesa já está na conta: segue na composição da fatura; o consumo do orçamento o desconta.
        var pix = linkIds.Count == 0 ? null : await CardPixFundingReader.LoadAsync(db, workspaceId, ct);
        var pixPurchaseIds = pix?.ByPurchase.Keys.ToList() ?? [];
        var alreadySpentByInvoice = pixPurchaseIds.Count == 0 ? [] : (await db.FinancialCreditCardInstallments.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId && i.InvoiceId != null && invoiceIds.Contains(i.InvoiceId.Value) && i.Status == CreditCardInstallmentStatus.Active && pixPurchaseIds.Contains(i.PurchaseId)
                && db.FinancialCreditCardPurchases.Any(p => p.Id == i.PurchaseId && p.Status == CreditCardPurchaseStatus.Active))
            .Select(i => new { InvoiceId = i.InvoiceId!.Value, i.PurchaseId, i.Amount }).ToListAsync(ct)).GroupBy(i => i.InvoiceId).ToDictionary(g => g.Key, g => g.Sum(i => pix!.OfPurchase(i.PurchaseId, i.Amount)));
        var historical = (await db.FinancialCreditCardImportedInstallments.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId && i.InvoiceId != null && invoiceIds.Contains(i.InvoiceId.Value) && i.IsHistorical && i.Status == FinancialCreditCardImportedInstallmentStatus.Active)
            .GroupBy(i => i.InvoiceId!.Value).Select(g => new { Id = g.Key, Amount = g.Sum(i => i.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Amount);
        var adjustments = (await db.FinancialCreditCardInvoiceAdjustments.AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId && invoiceIds.Contains(a.InvoiceId) && a.Status == FinancialCreditCardInvoiceAdjustmentStatus.Active)
            .GroupBy(a => a.InvoiceId).Select(g => new { Id = g.Key, Amount = g.Sum(a => a.Nature == FinancialCreditCardInvoiceAdjustmentNature.Debit ? a.Amount : -a.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Amount);
        var payments = (await db.FinancialCreditCardInvoicePayments.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && invoiceIds.Contains(p.InvoiceId) && p.Status == FinancialCreditCardInvoicePaymentStatus.Active)
            .GroupBy(p => p.InvoiceId).Select(g => new { Id = g.Key, Amount = g.Sum(p => p.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Amount);

        // Parcelas ainda sem fatura: comprometem o limite, mas não são obrigação com vencimento.
        var unbilled = (await (from i in db.FinancialCreditCardInstallments.AsNoTracking()
                               join p in db.FinancialCreditCardPurchases.AsNoTracking() on i.PurchaseId equals p.Id
                               where i.WorkspaceId == workspaceId && p.WorkspaceId == workspaceId && i.InvoiceId == null && cardIds.Contains(p.CreditCardId)
                                  && i.Status == CreditCardInstallmentStatus.Active && p.Status == CreditCardPurchaseStatus.Active
                               group i.Amount by p.CreditCardId into g
                               select new { Id = g.Key, Amount = g.Sum() }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Amount);

        var known = await db.FinancialCreditCardImportedInstallments.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId && cardIds.Contains(i.CreditCardId) && i.InvoiceId == null && i.IsHistorical && i.Status == FinancialCreditCardImportedInstallmentStatus.Active)
            .Select(i => new { i.CreditCardId, i.Id, i.Amount, i.DueDate }).ToListAsync(ct);

        var connectionIds = links.Select(l => l.ConnectionId).Distinct().ToList();
        // A conexão também traz as contas bancárias: aqui só interessam os cartões vinculados.
        var externalCardIds = links.Select(l => l.PluggyAccountId).Distinct().ToList();
        var transactions = connectionIds.Count == 0 ? [] : await db.PluggyImportedTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && connectionIds.Contains(t.ConnectionId) && externalCardIds.Contains(t.PluggyAccountId)
                && (t.Status == PluggyTransactionStatus.Pending || (t.TotalInstallments != null && t.TotalInstallments > 1))).ToListAsync(ct);
        // Todas as linhas (estornos E compras: a compra efetiva é a evidência de que uma assinatura já foi cobrada), só com as colunas usadas.
        var postedSingles = connectionIds.Count == 0 ? [] : await db.PluggyImportedTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && connectionIds.Contains(t.ConnectionId) && externalCardIds.Contains(t.PluggyAccountId)
                && t.Status == PluggyTransactionStatus.Posted && (t.TotalInstallments == null || t.TotalInstallments <= 1))
            .Select(t => new CardMovement(t.Id, t.ConnectionId, t.PluggyAccountId, t.Date, t.Amount, t.Currency, t.Type, t.ClassificationReason, t.MissingSyncCount, t.Description, t.DescriptionRaw)).ToListAsync(ct);
        var postings = linkIds.Count == 0 ? [] : (await db.PluggyPostings.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && linkIds.Contains(p.AccountLinkId))
            .Select(p => new { p.ImportedTransactionId, p.State, p.Kind, p.AppliedAmount, p.AppliedDate }).ToListAsync(ct)).ToDictionary(p => p.ImportedTransactionId);
        var detectedRecurrences = await db.FinancialRecurrences.AsNoTracking().Where(r => r.WorkspaceId == workspaceId
            && r.Origin == RecurrenceOrigin.PluggyDetected && r.Status == RecurrenceStatus.Active && r.FinancialCreditCardId != null
            && cardIds.Contains(r.FinancialCreditCardId.Value)).ToListAsync(ct);
        var manualRecurrences = await db.FinancialRecurrences.AsNoTracking().Where(r => r.WorkspaceId == workspaceId
            && r.Origin == RecurrenceOrigin.Manual && r.Status == RecurrenceStatus.Active && r.FinancialCreditCardId != null
            && cardIds.Contains(r.FinancialCreditCardId.Value)).ToListAsync(ct);
        var manualIds = manualRecurrences.Select(r => r.Id).ToList();
        // Vínculo persistido: ocorrência materializada já é compra do cartão (compõe a fatura), então a projeção não a repete.
        var materialized = manualIds.Count == 0 ? [] : (await db.FinancialRecurrenceMaterializations.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId && manualIds.Contains(m.RecurrenceId)).Select(m => new { m.RecurrenceId, m.OccurrenceNumber }).ToListAsync(ct))
            .Select(m => (m.RecurrenceId, m.OccurrenceNumber)).ToHashSet();

        // Categoria da série: a de suas parcelas já lançadas (compras ativas). Só vale quando é única e não é o marcador "Outros"; parcelas projetadas herdam, nada é gravado.
        var fallbackCategories = (await db.FinancialCategories.AsNoTracking().Where(c => c.WorkspaceId == workspaceId).Select(c => new { c.Id, c.Name }).ToListAsync(ct))
            .Where(c => PluggyFinancialMapper.Normalize(c.Name) == "outros").Select(c => c.Id).ToHashSet();
        var seriesRows = await (from p in db.PluggyPostings.AsNoTracking()
                                join i in db.PluggyImportedTransactions.AsNoTracking() on p.ImportedTransactionId equals i.Id
                                join pu in db.FinancialCreditCardPurchases.AsNoTracking() on p.CreditCardPurchaseId equals pu.Id
                                where p.WorkspaceId == workspaceId && p.State == PluggyPostingState.Applied && p.Kind == PluggyPostingKind.CardPurchase && i.TotalInstallments > 1
                                    && pu.Status == CreditCardPurchaseStatus.Active && cardIds.Contains(pu.CreditCardId)
                                select new { pu.CreditCardId, pu.CategoryId, i.Description, i.DescriptionRaw, Total = i.TotalInstallments }).ToListAsync(ct);
        var seriesByCard = seriesRows.Where(r => r.Total is > 1 && !fallbackCategories.Contains(r.CategoryId))
            .GroupBy(r => (r.CreditCardId, Key: $"{CardInstallmentProjector.BaseKey(string.IsNullOrWhiteSpace(r.Description) ? r.DescriptionRaw : r.Description)}|{r.Total}"))
            .Where(g => g.Select(r => r.CategoryId).Distinct().Count() == 1)
            .ToLookup(g => g.Key.CreditCardId, g => (g.Key.Key, Category: g.First().CategoryId));

        var result = new List<CardFacts>();
        foreach (var dto in dtos)
        {
            linkByCard.TryGetValue(dto.Id, out var link);
            var cardBills = link is null ? [] : bills.Where(b => b.AccountLinkId == link.Id).ToList();
            // O par limite/disponível vem junto da instituição; o cadastrado só completa quando ela não informa o limite. O cálculo local é do motor.
            var creditLimit = link is { AvailableCreditLimit: not null, CreditLimit: { } bankLimit } ? bankLimit : Parse(dto.CreditLimit);
            var source = link?.AvailableCreditLimit is not null ? CardInfo.BankLimit
                : link is { LastSyncedAt: null } ? CardInfo.UnavailableLimit : CardInfo.CalculatedLimit;
            accounts.TryGetValue(dto.DefaultPaymentAccountId ?? Guid.Empty, out var payer);
            var info = new CardInfo(dto.Id, dto.Name, dto.Issuer, dto.LastFourDigits, dto.Scope, dto.Origin, dto.ClosingDay, dto.DueDay, creditLimit, link?.AvailableCreditLimit, source,
                payer is null ? null : dto.DefaultPaymentAccountId, payer?.Name, payer?.Scope.ToString(), payer?.IsPrimary ?? false,
                link?.Status.ToString() ?? "None", link?.LastSyncedAt, dto.IsArchived);

            // FAT-01: faturas fechadas antes da data inicial de importação são histórico (fora do corte): o banco as devolve em /bills, mas a composição e os pagamentos anteriores ao corte
            // não são importados, então elas nunca podem ser obrigação a pagar nem vencidas. Só vale para cartão vinculado com data de início.
            var cardInvoices = invoices.Where(i => i.CreditCardId == dto.Id).ToLookup(i => link?.ImportFrom is { } importFrom && i.ClosingDate < importFrom);
            var invoiceFacts = cardInvoices[false].Select(i =>
            {
                var matchingBills = cardBills.Where(b => b.ClosingDate == i.ClosingDate).Take(2).ToList();
                var bill = matchingBills.Count == 1 ? matchingBills[0] : null;
                var closed = i.OfficialVersion > 0 || i.IsClosedByInstitution;
                decimal? confirmed = i.InstitutionTotal ?? i.OfficialTotal;
                var composition = installments.GetValueOrDefault(i.Id) + historical.GetValueOrDefault(i.Id) + adjustments.GetValueOrDefault(i.Id);
                return new CardInvoiceFact(i.Id, i.CycleStartDate, i.ClosingDate, i.DueDate, i.Competence, closed, confirmed,
                    i.InstitutionTotal is not null ? i.InstitutionSource ?? "Institution" : i.OfficialTotal is not null ? "OfficialStatement" : null,
                    composition, payments.GetValueOrDefault(i.Id), bill?.Reconciliation.ToString() ?? "NotVerified", bill?.ReconciliationReason,
                    bill is null || !billPaid.TryGetValue(bill.Id, out var reported)
                        ? null : reported, financedByInvoice.GetValueOrDefault(i.Id), bill?.LastObservedAt, alreadySpentByInvoice.GetValueOrDefault(i.Id));
            }).ToList();

            var pending = new List<PendingPurchaseFact>();
            var observations = new List<InstallmentObservation>();
            // Financiamento de saldo de fatura: só com a evidência da própria série (parcelas estruturadas + categoria "Credit card payment" + cronograma idêntico), nunca pela descrição sozinha.
            var financingSeries = link is null ? new HashSet<string>() : InvoiceFinancingEvidence.ConfirmedSeries(transactions
                .Where(t => t.ConnectionId == link.ConnectionId && t.PluggyAccountId == link.PluggyAccountId)
                .Select(t => FinancingObservation.FromCardDebit(dto.Id, t)).OfType<FinancingObservation>());
            bool IsFinancing(PluggyImportedTransaction t) => FinancingObservation.FromCardDebit(dto.Id, t) is { } observation
                && InvoiceFinancingEvidence.IsFinancing(observation, financingSeries);
            if (link is not null)
            {
                foreach (var t in transactions.Where(t => t.ConnectionId == link.ConnectionId && t.PluggyAccountId == link.PluggyAccountId))
                {
                    postings.TryGetValue(t.Id, out var posting);
                    var pixMatch = pix?.ByTransaction.GetValueOrDefault(t.Id);
                    var hasInstallments = t.TotalInstallments is > 1 && t.InstallmentNumber is >= 1 && t.InstallmentNumber <= t.TotalInstallments;
                    if (t.Status == PluggyTransactionStatus.Pending)
                    {
                        // Pendente que sumiu da origem, ou já tratado pelo usuário, não é obrigação conhecida.
                        if (t.MissingSyncCount > 0 || posting?.State is PluggyPostingState.Ignored or PluggyPostingState.Applied or PluggyPostingState.Covered) continue;
                        var decision = PluggyFinancialMapper.Decide(ImportedFacts.From(t, link) with { Status = PluggyTransactionStatus.Posted }, today, pixMatch is null ? null : PluggyResolution.AsCardPurchase);
                        if (decision.Disposition != PluggyDisposition.CardPurchase || decision.Amount <= 0m) continue;
                        var text = string.IsNullOrWhiteSpace(t.Description) ? t.DescriptionRaw ?? decision.Description : t.Description;
                        if (hasInstallments) observations.Add(new(t.Id.ToString("N"), text!, decision.Amount, t.InstallmentNumber!.Value, t.TotalInstallments!.Value, decision.Date, false, null, null, IsFinancing(t), pixMatch?.Principal));
                        else pending.Add(new(t.Id.ToString("N"), text!, decision.Amount, decision.Date, pixMatch?.AlreadySpent(decision.Amount) ?? 0m));
                    }
                    else if (hasInstallments && posting is { State: PluggyPostingState.Applied, Kind: PluggyPostingKind.CardPurchase, AppliedAmount: { } applied, AppliedDate: { } date })
                    {
                        var bill = t.BillId is null ? null : cardBills.FirstOrDefault(b => b.PluggyBillId == t.BillId);
                        var text = string.IsNullOrWhiteSpace(t.Description) ? t.DescriptionRaw ?? string.Empty : t.Description;
                        observations.Add(new(t.Id.ToString("N"), text, applied, t.InstallmentNumber!.Value, t.TotalInstallments!.Value, date, true, bill?.ClosingDate, bill?.DueDate, IsFinancing(t), pixMatch?.Principal));
                    }
                }
            }

            // Estornos e créditos contratados que o emissor lançou, pendentes ou efetivados; pagamento de fatura e crédito genérico não servem de evidência.
            var credits = link is null ? [] : transactions.Select(CardMovement.From).Concat(postedSingles)
                .Where(t => t.ConnectionId == link.ConnectionId && t.PluggyAccountId == link.PluggyAccountId && t.MissingSyncCount == 0 && t.Date is not null && t.Amount is not null and not 0m && t.Type == "CREDIT"
                    && t.Currency is null or "" or "BRL" && t.ClassificationReason is "CardRefund" or "CardCreditOperation" && postings.GetValueOrDefault(t.Id)?.State != PluggyPostingState.Ignored)
                .Select(t => new CardCreditFact(Math.Abs(t.Amount!.Value), PluggyFinancialMapper.BusinessDate(t.Date!.Value))).ToList();

            var recurring = new List<RecurringChargeFact>();
            var cardSchedule = CardCycleSchedule.Resolve(cardBills.Select(BillFactOf).ToList(), today, dto.ClosingDay, dto.DueDay);
            var cardManual = manualRecurrences.Where(r => r.FinancialCreditCardId == dto.Id).ToList();
            // A fatura aberta começa antes de hoje, e a anterior ainda não venceu quando o ciclo fechou mas o banco não devolveu o total: ambas seguem compostas pelas assinaturas do período
            // (o motor absorve o que o banco já fechou).
            var openCycle = cardSchedule.CycleFor(today);
            var previousCycle = cardSchedule.CycleFor(openCycle.CycleStartDate.AddDays(-1));
            var manualFrom = previousCycle.DueDate >= today ? previousCycle.CycleStartDate : openCycle.CycleStartDate;
            // Cobrança efetiva já importada do banco no mesmo ciclo (mesma descrição) substitui a projeção.
            bool AlreadyObserved(string description, DateOnly chargeDate) => link is not null && postedSingles.Any(t => t.ConnectionId == link.ConnectionId && t.PluggyAccountId == link.PluggyAccountId
                && t.Date is { } date
                && PluggyFinancialMapper.Normalize(t.Description ?? t.DescriptionRaw) == PluggyFinancialMapper.Normalize(description)
                && CardCycleSchedule.Resolve([], today, dto.ClosingDay, dto.DueDay).CycleFor(PluggyFinancialMapper.BusinessDate(date)).Competence == cardSchedule.CycleFor(chargeDate).Competence);
            foreach (var recurrence in cardManual)
            {
                IReadOnlyList<RecurrenceOccurrenceDto> occurrences;
                try { occurrences = FinancialRecurrenceCalendar.CalculateOccurrences(recurrence, manualFrom, today.AddMonths(RecurringHorizonMonths)); } catch (ArgumentException) { continue; }
                foreach (var occurrence in occurrences.Where(o => !materialized.Contains((recurrence.Id, o.Sequence)) && !AlreadyObserved(recurrence.Description, o.Date)))
                    recurring.Add(new(recurrence.Id, recurrence.Description, occurrence.Amount, occurrence.Date, recurrence.IsEstimated, true, occurrence.Sequence, recurrence.FinancialCategoryId));
            }
            // A definição do usuário prevalece sobre a detecção só quando é comprovadamente a mesma assinatura (mesmo cartão, mensal, mesma descrição normalizada E mesmo valor).
            // Descrição igual com valor diferente pode ser outra assinatura: preserva as duas (o Razão sinaliza a possível duplicidade para revisão).
            foreach (var recurrence in detectedRecurrences.Where(r => r.FinancialCreditCardId == dto.Id && !cardManual.Any(m => SameSubscription(m, r))))
            {
                var occurrences = FinancialRecurrenceCalendar.CalculateOccurrences(recurrence, today, today.AddMonths(RecurringHorizonMonths));
                foreach (var occurrence in occurrences.Where(o => !AlreadyObserved(recurrence.Description, o.Date)))
                    recurring.Add(new(recurrence.Id, recurrence.Description, recurrence.Amount, occurrence.Date, recurrence.IsEstimated));
            }
            result.Add(new(info, cardBills.Select(BillFactOf).ToList(), invoiceFacts, pending, observations,
                known.Where(k => k.CreditCardId == dto.Id).Select(k => new KnownImportedFact(k.Id, k.Amount, k.DueDate)).ToList(), recurring,
                seriesByCard[dto.Id].ToDictionary(x => x.Key, x => x.Category))
            {
                Credits = credits, UnbilledInstallments = unbilled.GetValueOrDefault(dto.Id), InvoicesBeforeImport = cardInvoices[true].Select(i => i.Id).ToHashSet(),
            });
        }
        return result;
    }

    /// <summary>Movimento importado do cartão com o que a projeção usa (estornos e cobranças já efetivadas).</summary>
    private sealed record CardMovement(Guid Id, Guid ConnectionId, string PluggyAccountId, DateTimeOffset? Date, decimal? Amount, string? Currency, string? Type, string ClassificationReason,
        int MissingSyncCount, string? Description, string? DescriptionRaw)
    {
        public static CardMovement From(PluggyImportedTransaction t) =>
            new(t.Id, t.ConnectionId, t.PluggyAccountId, t.Date, t.Amount, t.Currency, t.Type, t.ClassificationReason, t.MissingSyncCount, t.Description, t.DescriptionRaw);
    }

    /// <summary>Evidência suficiente de que duas definições são a mesma assinatura: mesmo cartão, mensal, descrição normalizada e valor.</summary>
    internal static bool SameSubscription(FinancialRecurrence manual, FinancialRecurrence detected) =>
        manual.FinancialCreditCardId == detected.FinancialCreditCardId && manual.Frequency == RecurrenceFrequency.Monthly && detected.Frequency == RecurrenceFrequency.Monthly
        && PluggyFinancialMapper.Normalize(manual.Description) == PluggyFinancialMapper.Normalize(detected.Description) && manual.Amount == detected.Amount;

    /// <summary>Fatura do banco com o instante da última observação (validade de um total de fatura aberta).</summary>
    private static PluggyBillFact BillFactOf(PluggyCardBill b) => new(b.PluggyBillId, b.ClosingDate, b.DueDate, b.TotalAmount, b.Currency) { ObservedAt = b.LastObservedAt };

    private static decimal Parse(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
