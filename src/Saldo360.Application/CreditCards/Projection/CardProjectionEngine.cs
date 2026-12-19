using Saldo360.Domain.CreditCards;

namespace Saldo360.Application.CreditCards.Projection;

/// <summary>
/// Regras de obrigação do cartão (T09.4), numa só fonte para o módulo de cartões, a Agenda, o saldo projetado e o Dashboard:
/// <list type="number">
/// <item>Fatura fechada pelo banco: a obrigação é o <b>total bancário</b>. Compras, parcelas, encargos, estornos e itens pendentes do mesmo ciclo NÃO
/// são somados de novo (o banco já os considerou); a composição local só serve de conciliação.</item>
/// <item>Fatura aberta (o ciclo que fecha primeiro): composição conhecida + compras pendentes + parcelas já devolvidas pelo banco + estimadas. É provisória.</item>
/// <item>Fatura futura: parcelas conhecidas e estimadas e o que já foi lançado nela. Provisória.</item>
/// </list>
/// Pagamentos reduzem o saldo a pagar de cada fatura uma única vez; o excedente é sinalizado, nunca escondido. Nada daqui é gravado.
/// </summary>
public static class CardProjectionEngine
{
    /// <summary>
    /// Total corrente de uma fatura ABERTA informado pelo banco, validado: mesma competência (mês do vencimento) da fatura do mesmo cartão, fechamento ainda por vir, total explícito (zero é um total
    /// válido; ausente é indisponível), moeda BRL e observação recente (instante conhecido e dentro de <see cref="OpenBankTotalMaxAgeDays"/>). Várias observações da mesma competência: vale a mais recente.
    /// Total da fatura NÃO é pagamento mínimo, saldo da conta nem total da compra parcelada: só o campo de total da fatura é lido. Devolve o motivo quando um candidato foi descartado.
    /// </summary>
    internal static (Saldo360.Application.Pluggy.PluggyBillFact? Bill, string? IgnoredReason) OpenBankBill(IReadOnlyList<Saldo360.Application.Pluggy.PluggyBillFact> bills, string competence, DateOnly today)
    {
        var candidates = bills.Where(b => b.Total is not null && b.ClosingDate is { } closing && closing >= today && b.DueDate?.ToString("yyyy-MM") == competence).ToList();
        if (candidates.Count == 0) return (null, null);
        Saldo360.Application.Pluggy.PluggyBillFact? best = null; string? reason = null;
        foreach (var bill in candidates.OrderByDescending(b => b.ObservedAt))
        {
            if (bill.Total < 0m) { reason ??= "BankTotalInvalid"; continue; }
            if (bill.Currency is { Length: > 0 } currency && !currency.Equals("BRL", StringComparison.OrdinalIgnoreCase)) { reason ??= "BankTotalCurrency"; continue; }
            if (bill.ObservedAt is not { } at) { reason ??= "BankTotalStale"; continue; }
            var observed = Saldo360.Domain.Common.BusinessCalendar.Today(at);
            if (observed < today.AddDays(-OpenBankTotalMaxAgeDays) || observed > today.AddDays(1)) { reason ??= "BankTotalStale"; continue; }
            best = bill; reason = null; break;
        }
        return (best, best is null ? reason : null);
    }

    private sealed class Cycle(DateOnly closing)
    {
        public DateOnly Closing { get; } = closing;
        public DateOnly CycleStart { get; set; }
        public DateOnly Due { get; set; }
        public string Competence { get; set; } = string.Empty;
        public CardInvoiceFact? Fact { get; set; }
        public decimal PendingKnown { get; set; }
        public decimal KnownInstallments { get; set; }
        public decimal Estimated { get; set; }
        public decimal Financed { get; set; }
        public decimal Provision { get; set; }
        public decimal PendingAlreadySpent { get; set; }
        public decimal EstimatedAlreadySpent { get; set; }
        public int Absorbed { get; set; }
    }

    /// <summary>Um total de fatura ABERTA informado pelo banco só vale se observado recentemente: observação mais velha que isto é ignorada (a projeção local segue valendo) e sinalizada.</summary>
    public const int OpenBankTotalMaxAgeDays = 3;
    /// <summary>Ciclos à frente em que a provisão de consumo pode cair (o horizonte da projeção consolidada é de 36 meses).</summary>
    public const int ProvisionHorizonCycles = 40;

    /// <summary>Acima disto a combinação de créditos deixa de ser evidência: com muitos valores, alguma soma bate com a diferença por acaso.</summary>
    public const int MaxCombinedCredits = 8;

    /// <summary>
    /// O que faltou pagar da fatura fechada é exatamente a soma de estornos lançados entre o fechamento e o vencimento: o emissor os abateu do valor cobrado. Sem soma exata, nada é abatido.
    /// </summary>
    private static bool SettledByCredits(IReadOnlyList<CardCreditFact> credits, Cycle cycle, decimal owed)
    {
        if (owed <= 0m) return false;
        var eligible = credits.Where(c => c.Amount > 0m && c.Date > cycle.Closing && c.Date <= cycle.Due).Select(c => c.Amount).ToList();
        if (eligible.Count > MaxCombinedCredits) return eligible.Sum() == owed;
        var sums = new HashSet<decimal> { 0m };
        foreach (var amount in eligible) sums.UnionWith(sums.Select(s => s + amount).ToList());
        return sums.Contains(owed);
    }

    /// <summary>
    /// Limite do cartão numa só regra. Com o disponível informado pela instituição, o utilizado é a diferença para o limite. Sem ele, o utilizado soma o que falta pagar das faturas do
    /// período importado, as parcelas sem fatura e as obrigações conhecidas; pagamento só abate a própria fatura, então o de uma fatura cujas compras não foram importadas não vira limite.
    /// </summary>
    private static CardInfo WithLimit(CardFacts facts, IReadOnlyList<CardInvoiceProjection> invoices)
    {
        var card = facts.Card;
        if (card.LimitSource == CardInfo.UnavailableLimit) return card with { UsedLimit = null, AvailableLimit = null };
        if (card.LimitSource == CardInfo.BankLimit)
            return card with { UsedLimit = card.CreditLimit > 0m && card.AvailableLimit is { } available ? Math.Max(0m, card.CreditLimit - available) : null };

        var projected = invoices.Where(i => i.InvoiceId is not null).ToDictionary(i => i.InvoiceId!.Value);
        decimal Committed(CardInvoiceFact invoice) =>
            invoice.ClosedByBank ? projected.GetValueOrDefault(invoice.InvoiceId)?.Remaining ?? Math.Max(0m, (invoice.ConfirmedTotal ?? invoice.Composition) - invoice.Paid)
            : invoice.Paid > 0m ? Math.Max(0m, invoice.Composition - invoice.Paid)
            : invoice.Composition; // crédito lançado na fatura aberta reduz o comprometido
        var used = Math.Max(0m, facts.Invoices.Sum(Committed) + facts.UnbilledInstallments + facts.KnownImported.Sum(k => k.Amount));
        return card with { UsedLimit = used, AvailableLimit = card.CreditLimit > 0m ? card.CreditLimit - used : null };
    }

    public static CardProjection Compute(CardFacts facts, DateOnly today)
    {
        var card = facts.Card;
        var schedule = CardCycleSchedule.Resolve(facts.Bills, today, card.ClosingDay, card.DueDay);
        var closedByBank = facts.Invoices.Where(i => i.ClosedByBank).Select(i => i.Closing)
            .Concat(facts.Bills.Where(b => b.ClosingDate is { } c && c <= today && b.Total is not null).Select(b => b.ClosingDate!.Value)).ToList();
        DateOnly? latestClosed = closedByBank.Count == 0 ? null : closedByBank.Max();

        var cycles = new Dictionary<DateOnly, Cycle>();
        var occurrences = new List<(Cycle Cycle, string Kind, string Key, string Description, decimal Amount, DateOnly Date, int? Number, int? Total, string Quality, Guid? CategoryId, decimal AlreadySpent)>();
        Cycle Ensure(DateOnly closing, DateOnly start, DateOnly due, string competence)
        {
            if (cycles.TryGetValue(closing, out var cycle)) return cycle;
            // A mesma competência (mês do vencimento) é a mesma fatura: um dia de fechamento ligeiramente diferente da agenda não cria uma segunda.
            var sameCompetence = cycles.Values.FirstOrDefault(c => c.Competence == competence);
            if (sameCompetence is not null) return sameCompetence;
            return cycles[closing] = new Cycle(closing) { CycleStart = start, Due = due, Competence = competence };
        }
        Cycle EnsureFrom(CreditCardInvoiceCalendar calendar) => Ensure(calendar.ClosingDate, calendar.CycleStartDate, calendar.DueDate, calendar.Competence);

        foreach (var fact in facts.Invoices) Ensure(fact.Closing, fact.CycleStart, fact.Due, fact.Competence).Fact = fact;

        // Compras pendentes (à vista): entram na fatura aberta; se o ciclo já foi fechado pelo banco, o total bancário já as absorveu
        // (salvo quando a fatura conciliada prova que ficaram para a seguinte).
        foreach (var pending in facts.Pending)
        {
            var calendar = schedule.CycleForUnbilled(pending.Date, facts.Invoices);
            var cycle = EnsureFrom(calendar);
            if (cycle.Fact is { ClosedByBank: true } || latestClosed is { } closed && cycle.Closing <= closed) { cycle.Absorbed++; continue; }
            cycle.PendingKnown += pending.Amount; cycle.PendingAlreadySpent += pending.AlreadySpent;
            occurrences.Add((cycle, "Pending", pending.SourceId, pending.Description, pending.Amount, pending.Date, null, null, "Known", null, pending.AlreadySpent));
        }

        // Compras parceladas: parcelas já devolvidas (pendentes) e as estimadas por evidência.
        var chains = CardInstallmentProjector.Build(facts.Installments, schedule, latestClosed, facts.Invoices);
        foreach (var chain in chains)
        {
            foreach (var installment in chain.Installments.Where(i => i.Origin != InstallmentOrigin.InInvoice))
            {
                var cycle = Ensure(installment.Closing, installment.Closing.AddMonths(-1).AddDays(1), installment.Due, installment.Due.ToString("yyyy-MM"));
                if (installment.Absorbed || cycle.Fact is { ClosedByBank: true }) { cycle.Absorbed++; continue; }
                var estimated = installment.Origin != InstallmentOrigin.Known;
                // Cada prestação (inclusive a de financiamento de saldo de fatura) é consumo da competência da sua fatura, como numa compra parcelada: o valor já traz principal e juros embutidos informados pelo banco.
                if (installment.Origin == InstallmentOrigin.Known) cycle.KnownInstallments += installment.Amount; else cycle.Estimated += installment.Amount;
                if (estimated) cycle.EstimatedAlreadySpent += installment.AlreadySpent; else cycle.PendingAlreadySpent += installment.AlreadySpent;
                // Financiamento é só um rótulo/destaque: o valor segue dentro de KnownInstallments/Estimated e do total da fatura (nunca somado duas vezes).
                if (chain.IsFinancing) cycle.Financed += installment.Amount;
                var kind = chain.IsFinancing ? "InvoiceFinancing" : estimated ? "EstimatedInstallment" : "KnownInstallment";
                var occurrenceKey = $"{chain.Key}:{installment.Number}:{installment.SourceId ?? installment.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}";
                occurrences.Add((cycle, kind, occurrenceKey, chain.Description, installment.Amount, installment.Due, installment.Number, installment.Total,
                    estimated ? (chain.Status == ChainStatus.Estimated ? "Estimated" : "Partial") : "Known",
                    facts.SeriesCategories is { } series && series.TryGetValue($"{CardInstallmentProjector.BaseKey(chain.Description)}|{chain.Total}", out var seriesCategory) ? seriesCategory : null, installment.AlreadySpent));
            }
        }

        // Recorrências inferidas nunca viram realizado: são somente componentes estimados da fatura e desaparecem quando a cobrança efetiva do ciclo existe.
        foreach (var recurring in facts.Recurring ?? [])
        {
            var cycle = EnsureFrom(schedule.CycleFor(recurring.ChargeDate));
            if (cycle.Fact is { ClosedByBank: true } || latestClosed is { } closed && cycle.Closing <= closed) { cycle.Absorbed++; continue; }
            // Assinatura manual de valor fixo é compromisso declarado (comprometido); a de valor estimado e toda detecção do Pluggy são estimativa.
            var committed = recurring.Manual && !recurring.IsEstimated;
            if (committed) cycle.PendingKnown += recurring.Amount; else cycle.Estimated += recurring.Amount;
            var key = recurring.Sequence is { } sequence ? $"{recurring.RecurrenceId}:{sequence}" : $"{recurring.RecurrenceId}:{recurring.ChargeDate:yyyyMMdd}";
            occurrences.Add((cycle, recurring.Manual ? "ManualRecurring" : "Recurring", key, recurring.Description, recurring.Amount, recurring.ChargeDate, null, null, committed ? "Known" : "Estimated", recurring.CategoryId, 0m));
        }

        // Provisão de consumo: só em fatura ainda aberta ou futura (ciclo não encerrado); fatura fechada ou aguardando o banco já tem todo o consumo do ciclo.
        if (facts.Provisions is { Count: > 0 } provisions)
        {
            var calendars = new List<CreditCardInvoiceCalendar>();
            var next = schedule.CycleFor(today);
            for (var k = 0; k < ProvisionHorizonCycles; k++) { calendars.Add(next); next = schedule.CycleFor(next.ClosingDate.AddDays(1)); }
            foreach (var provision in provisions.Where(p => p.Amount > 0m))
            {
                if (calendars.FirstOrDefault(c => c.Competence == provision.Competence) is not { } calendar) continue;
                var cycle = EnsureFrom(calendar);
                if (cycle.Closing < today || cycle.Fact is { ClosedByBank: true } || latestClosed is { } closed && cycle.Closing <= closed) continue;
                cycle.Estimated += provision.Amount; cycle.Provision += provision.Amount;
                occurrences.Add((cycle, "ConsumptionProvision", $"provision:{provision.Competence}", "Provisão de consumo do cartão", provision.Amount, cycle.Closing, null, null, "Estimated", null, 0m));
            }
        }

        // Um total válido de fatura aberta informado pelo banco existe por si só, mesmo sem nenhum lançamento local naquela competência: não pode se perder.
        foreach (var bill in facts.Bills.Where(b => b.Total is not null && b.ClosingDate is { } c && c >= today && b.DueDate is not null))
            if (OpenBankBill(facts.Bills, bill.DueDate!.Value.ToString("yyyy-MM"), today).Bill is not null)
                Ensure(bill.ClosingDate!.Value, bill.ClosingDate.Value.AddMonths(-1).AddDays(1), bill.DueDate.Value, bill.DueDate.Value.ToString("yyyy-MM"));

        // O ciclo aberto sempre existe, mesmo vazio, para que o cartão tenha "a fatura atual".
        EnsureFrom(schedule.CycleFor(today));

        var nonClosed = cycles.Values.Where(c => c.Fact is not { ClosedByBank: true }).OrderBy(c => c.Closing).ToList();
        var upcoming = nonClosed.Where(c => c.Closing >= today).Select(c => (DateOnly?)c.Closing).FirstOrDefault();
        // Parcelas que a série não permite projetar não têm mês certo: sinalizam todas as faturas ainda não fechadas, sem inventar valor.
        var unprojectedTotal = chains.Sum(c => c.Unprojected);
        var ambiguousChains = chains.Count(c => c.Status == ChainStatus.Ambiguous);
        var invoices = new List<CardInvoiceProjection>();
        foreach (var cycle in cycles.Values.OrderBy(c => c.Closing))
        {
            var fact = cycle.Fact;
            var closed = fact is { ClosedByBank: true };
            var phase = closed ? InvoicePhase.Closed : upcoming is null || cycle.Closing <= upcoming ? InvoicePhase.Open : InvoicePhase.Future;
            var composition = fact?.Composition ?? 0m;
            // Informativo: quanto do total é prestação de financiamento de fatura (já incluído em composição/parcelas, nunca somado de novo).
            var financed = cycle.Financed + (fact?.Financed ?? 0m);
            var localTotal = composition + cycle.PendingKnown + cycle.KnownInstallments + cycle.Estimated;
            var projected = localTotal;
            var confirmed = closed ? fact!.ConfirmedTotal ?? composition : (decimal?)null;
            // Hierarquia: 1) total oficial da fatura fechada; 2) último total corrente VÁLIDO da fatura aberta; 3) projeção local. O total do banco substitui a composição local, não se soma a ela.
            var (openBank, openBankIgnored) = closed ? (null, null) : OpenBankBill(facts.Bills, cycle.Competence, today);
            var source = closed && fact!.ConfirmedTotal is not null ? "BankClosed" : openBank is not null ? "BankOpen" : "LocalProjection";
            decimal? bankTotal = closed ? fact!.ConfirmedTotal : openBank?.Total;
            var bankObservedAt = closed ? fact!.BankObservedAt : openBank?.ObservedAt;
            // O total corrente da fatura aberta não tem o consumo que ainda vai acontecer no ciclo: a provisão (já líquida das compras lançadas) soma-se a ele.
            var obligation = closed ? confirmed!.Value : openBank?.Total is { } openTotal ? openTotal + cycle.Provision : projected;
            // O emissor pode confirmar a quitação antes de o débito bancário entrar no caixa.
            // Os dois totais podem descrever os mesmos pagamentos e não são somados.
            var locallyPaid = fact?.Paid ?? 0m;
            var paid = Math.Max(locallyPaid, closed ? fact?.BankReportedPaid ?? 0m : 0m);
            var owed = Math.Max(0m, obligation - paid);
            var credited = closed && paid > 0m && SettledByCredits(facts.Credits, cycle, owed) ? owed : 0m;
            var remaining = owed - credited;
            var awaiting = !closed && cycle.Closing < today;
            var flags = new List<string>();
            if (awaiting) flags.Add(CardCoverageReasons.AwaitingBankBill);
            if (openBankIgnored is not null) flags.Add(openBankIgnored);
            var unprojected = closed ? 0 : unprojectedTotal;
            var ambiguous = closed ? 0 : ambiguousChains;
            if (unprojected > 0) flags.Add(CardCoverageReasons.UnprojectedInstallments);
            if (ambiguous > 0) flags.Add(CardCoverageReasons.AmbiguousInstallments);
            if (!closed && !schedule.Strong && (cycle.PendingKnown + cycle.KnownInstallments + cycle.Estimated - cycle.Provision > 0)) flags.Add(CardCoverageReasons.WeakSchedule);
            var state = obligation <= 0m || paid <= 0m ? InvoicePaymentState.Unpaid : paid > obligation ? InvoicePaymentState.Overpaid : remaining == 0m ? InvoicePaymentState.Paid : InvoicePaymentState.Partial;
            invoices.Add(new CardInvoiceProjection(
                card.Id, fact?.InvoiceId, cycle.Competence, cycle.CycleStart, cycle.Closing, cycle.Due, phase,
                closed ? ObligationBasis.BankTotal : phase == InvoicePhase.Open ? ObligationBasis.ProjectedOpen : ObligationBasis.ProjectedFuture,
                !closed, awaiting, bankTotal, closed ? fact!.ConfirmedSource : openBank is not null ? "BankOpenBill" : null, composition, cycle.PendingKnown, cycle.KnownInstallments, cycle.Estimated,
                projected, obligation, paid, remaining, state, fact?.Reconciliation ?? "NotVerified", fact?.ReconciliationReason, fact?.BankReportedPaid,
                closed ? confirmed - composition : null, cycle.Absorbed, unprojected, ambiguous, flags, financed, source, bankObservedAt, localTotal, bankTotal is { } bank ? bank - (localTotal - cycle.Provision) : null,
                cycle.Provision) { AlreadySpent = new(fact?.AlreadySpent ?? 0m, cycle.PendingAlreadySpent, cycle.EstimatedAlreadySpent), Credited = credited });
        }

        var items = new List<CardObligationItem>();
        foreach (var invoice in invoices.Where(i => i.Obligation > 0m || i.Paid > 0m))
            items.Add(new(card.Id, card.PayerAccountId, invoice.Due, invoice.Obligation, invoice.Paid, invoice.Remaining, ObligationKind.Invoice, invoice.Phase, invoice.InvoiceId, invoice.Competence, invoice.Basis));
        foreach (var known in facts.KnownImported)
            items.Add(new(card.Id, card.PayerAccountId, known.DueDate, known.Amount, 0m, known.Amount, ObligationKind.KnownImported, null, null, known.DueDate?.ToString("yyyy-MM")));

        var reasons = new List<string>();
        if (invoices.Any(i => i.AwaitingBankBill)) reasons.Add(CardCoverageReasons.AwaitingBankBill);
        if (invoices.Any(i => i.UnprojectedInstallments > 0)) reasons.Add(CardCoverageReasons.UnprojectedInstallments);
        if (invoices.Any(i => i.AmbiguousChains > 0)) reasons.Add(CardCoverageReasons.AmbiguousInstallments);
        if (invoices.Any(i => i.Flags.Contains(CardCoverageReasons.WeakSchedule))) reasons.Add(CardCoverageReasons.WeakSchedule);
        if (card.PayerAccountId is null) reasons.Add(CardCoverageReasons.MissingPayerAccount);
        if (facts.KnownImported.Any(k => k.DueDate is null)) reasons.Add(CardCoverageReasons.KnownWithoutDueDate);
        if (card.SyncStatus is "ConsentExpired" or "Attention") reasons.Add(CardCoverageReasons.SyncAttention);
        if (card.Origin == "Pluggy" && latestClosed is null) reasons.Add(CardCoverageReasons.NoBankHistory);
        var result = occurrences.Select(o => new CardOccurrence(card.Id, o.Kind, o.Key, o.Description, o.Amount, o.Date, o.Cycle.Closing, o.Cycle.Due, o.Cycle.Competence, o.Number, o.Total, o.Quality, o.CategoryId, o.AlreadySpent)).ToList();
        return new(WithLimit(facts, invoices), schedule, invoices, chains, items, new(reasons.Count == 0, reasons), result, facts.Provisions is not null);
    }
}
