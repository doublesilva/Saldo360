namespace Saldo360.Application.CreditCards.Projection;

// T09.4: modelo único de obrigações dos cartões. Tudo aqui é puro (sem banco, rede ou relógio): os fatos entram, as projeções saem.
// Nada disto é gravado como lançamento: faturas projetadas, parcelas conhecidas e estimadas são só leitura.

/// <summary>De onde vem a parcela: já está numa fatura, foi devolvida pelo banco mas ainda não faturada, ou foi estimada.</summary>
public enum InstallmentOrigin { InInvoice, Known, Estimated }

/// <summary>Fase do ciclo da fatura: fechada pelo banco, a aberta (próxima a fechar) ou futura.</summary>
public enum InvoicePhase { Closed, Open, Future }

/// <summary>De onde sai o valor da obrigação: total do banco (confirmado), projeção da fatura aberta ou projeção de fatura futura.</summary>
public enum ObligationBasis { BankTotal, ProjectedOpen, ProjectedFuture }

public enum InvoicePaymentState { Unpaid, Partial, Paid, Overpaid }

public enum ChainStatus { Complete, Estimated, Ambiguous, Interrupted, InsufficientEvidence, GapDetected }

public enum ObligationKind { Invoice, KnownImported }

/// <summary>Parcela devolvida pela instituição (numero/total) que pertence a uma compra parcelada do cartão.</summary>
public sealed record InstallmentObservation(
    string SourceId, string Description, decimal Amount, int Number, int Total, DateOnly Date,
    bool InInvoice, DateOnly? BillClosingDate, DateOnly? BillDueDate, bool Financing = false,
    /// <summary>Valor do Pix pago com o cartão que já é despesa na conta (principal da série inteira); nulo quando a parcela é uma compra comum.</summary>
    decimal? PixPrincipal = null);

/// <summary>Compra à vista ainda pendente (não faturada): entra na fatura aberta como valor provisório.</summary>
public sealed record PendingPurchaseFact(string SourceId, string Description, decimal Amount, DateOnly Date, decimal AlreadySpent = 0m);

/// <summary>
/// Quanto da fatura é Pix pago com o cartão cuja despesa já conta na conta bancária, por parte da fatura. Continua em todos os totais (é obrigação a pagar); só o consumo do orçamento o desconta.
/// </summary>
public sealed record InvoiceAlreadySpent(decimal Composition, decimal PendingKnown, decimal Estimated)
{
    public static readonly InvoiceAlreadySpent None = new(0m, 0m, 0m);
    public decimal Total => Composition + PendingKnown + Estimated;
}

/// <summary>Obrigação conhecida importada sem fatura (extrato histórico); vence na data informada, se houver.</summary>
public sealed record KnownImportedFact(Guid Id, decimal Amount, DateOnly? DueDate);
/// <summary>Cobrança recorrente de cartão. <c>Manual</c> = cadastrada pelo usuário (identidade lógica = recorrência + sequência; valor fixo é comprometido); detectada pelo Pluggy é sempre estimativa.</summary>
public sealed record RecurringChargeFact(Guid RecurrenceId, string Description, decimal Amount, DateOnly ChargeDate, bool IsEstimated, bool Manual = false, int? Sequence = null, Guid? CategoryId = null);

/// <summary>Uma fatura persistida do Saldo360, com a composição local, os pagamentos e o que o banco informou.</summary>
public sealed record CardInvoiceFact(
    Guid InvoiceId, DateOnly CycleStart, DateOnly Closing, DateOnly Due, string Competence,
    bool ClosedByBank, decimal? ConfirmedTotal, string? ConfirmedSource, decimal Composition, decimal Paid,
    string Reconciliation, string? ReconciliationReason, decimal? BankReportedPaid, decimal Financed = 0m, DateTimeOffset? BankObservedAt = null, decimal AlreadySpent = 0m)
{
    /// <summary>Tudo o que o banco cobrou nesta fatura é conhecido: conciliada e com a composição igual ao total. Um item fora dela comprovadamente não é dela.</summary>
    public bool IsFullyReconciled => ClosedByBank && Reconciliation == "Reconciled" && ConfirmedTotal == Composition;
}

/// <summary>Estorno ou crédito que o emissor lançou no cartão (valor positivo). Pagamento de fatura não é crédito.</summary>
public sealed record CardCreditFact(decimal Amount, DateOnly Date);

public sealed record CardInfo(
    Guid Id, string Name, string Issuer, string? LastFour, string? Scope, string Origin, int ClosingDay, int DueDay,
    decimal CreditLimit, decimal? AvailableLimit, string LimitSource, Guid? PayerAccountId, string? PayerName, string? PayerScope, bool PayerIsPrimary,
    string SyncStatus, DateTimeOffset? LastSyncedAt, bool IsArchived = false)
{
    /// <summary>Disponível informado pela instituição: prevalece sobre qualquer cálculo.</summary>
    public const string BankLimit = "Bank";
    /// <summary>Calculado com as faturas do período importado, as parcelas sem fatura e as obrigações conhecidas.</summary>
    public const string CalculatedLimit = "Saldo360";
    /// <summary>Cartão integrado sem limite informado e ainda sem movimentos para calcular: indisponível, nunca zero.</summary>
    public const string UnavailableLimit = "Unavailable";

    /// <summary>Limite comprometido, nunca negativo. Nulo = sem base para informar.</summary>
    public decimal? UsedLimit { get; init; }
}

/// <summary>Tudo o que o motor precisa sobre um cartão. Os fatos vêm do banco já filtrados pelo orçamento.</summary>
public sealed record CardFacts(
    CardInfo Card, IReadOnlyList<Saldo360.Application.Pluggy.PluggyBillFact> Bills, IReadOnlyList<CardInvoiceFact> Invoices,
    IReadOnlyList<PendingPurchaseFact> Pending, IReadOnlyList<InstallmentObservation> Installments, IReadOnlyList<KnownImportedFact> KnownImported,
    IReadOnlyList<RecurringChargeFact>? Recurring = null,
    /// <summary>Categoria única já conhecida de cada compra parcelada (chave "descrição-base|total"): as parcelas projetadas apenas a herdam, nada é gravado por ocorrência.</summary>
    IReadOnlyDictionary<string, Guid>? SeriesCategories = null,
    /// <summary>Provisão de consumo (só no cartão escolhido para carregá-la): uma por competência. Nula = o cartão não carrega provisão.</summary>
    IReadOnlyList<ConsumptionProvisionFact>? Provisions = null)
{
    /// <summary>Estornos e créditos do cartão: os lançados entre o fechamento e o vencimento podem ter abatido a fatura fechada.</summary>
    public IReadOnlyList<CardCreditFact> Credits { get; init; } = [];
    /// <summary>Parcelas ativas ainda sem fatura: já comprometem o limite.</summary>
    public decimal UnbilledInstallments { get; init; }
    /// <summary>Faturas fechadas antes do início da importação: histórico, nunca obrigação a pagar nem base do limite.</summary>
    public IReadOnlySet<Guid> InvoicesBeforeImport { get; init; } = new HashSet<Guid>();
}

/// <summary>
/// Provisão de consumo dos cartões PF numa competência: o valor configurado menos as compras novas (à vista e 1ª parcela) já lançadas ou pendentes nas faturas dessa competência,
/// somando todos os cartões pagos pela PF. Parcelas antigas, assinaturas fixas e financiamento de fatura não abatem. É estimativa: nunca vira lançamento.
/// </summary>
public sealed record ConsumptionProvisionFact(string Competence, decimal Target, decimal NewSpend)
{
    public decimal Amount => Math.Max(0m, Target - NewSpend);
}

public sealed record ProjectedInstallment(
    int Number, int Total, decimal Amount, DateOnly Closing, DateOnly Due, InstallmentOrigin Origin, bool Absorbed, string? SourceId, decimal AlreadySpent = 0m);

/// <summary>Compra parcelada reconstruída a partir das parcelas devolvidas. A estimativa só existe com evidência (periodicidade, valor e ciclo).</summary>
public sealed record InstallmentChain(
    string Key, string Description, int Total, decimal Amount, ChainStatus Status, string? Reason,
    IReadOnlyList<ProjectedInstallment> Installments, int Unprojected, bool IsFinancing = false)
{
    public int Estimated => Installments.Count(i => i.Origin == InstallmentOrigin.Estimated);
}

public sealed record CardInvoiceProjection(
    Guid CardId, Guid? InvoiceId, string Competence, DateOnly CycleStart, DateOnly Closing, DateOnly Due,
    InvoicePhase Phase, ObligationBasis Basis, bool Provisional, bool AwaitingBankBill,
    decimal? BankTotal, string? BankTotalSource, decimal Composition, decimal PendingKnown, decimal KnownInstallments, decimal Estimated,
    decimal ProjectedTotal, decimal Obligation, decimal Paid, decimal Remaining, InvoicePaymentState PaymentState,
    string Reconciliation, string? ReconciliationReason, decimal? BankReportedPaid, decimal? Difference,
    int AbsorbedItems, int UnprojectedInstallments, int AmbiguousChains, IReadOnlyList<string> Flags,
    /// <summary>Quanto do total é prestação de financiamento de saldo de fatura. Informativo: o valor JÁ está em <c>Composition</c>/<c>KnownInstallments</c>/<c>Estimated</c> (é consumo da competência, como uma compra parcelada) e nunca é somado de novo.</summary>
    decimal Financed = 0m,
    /// <summary>
    /// Fonte do valor da fatura (hierarquia): <c>BankClosed</c> = total oficial de fechamento; <c>BankOpen</c> = último total corrente válido informado pelo banco para a fatura aberta;
    /// <c>LocalProjection</c> = compras, parcelas conhecidas, assinaturas e estimativas do próprio motor. O total do banco SUBSTITUI a composição local como referência (<c>Obligation</c>), nunca se soma a ela.
    /// </summary>
    string Source = "LocalProjection",
    /// <summary>Instante da observação bancária que originou <see cref="BankTotal"/>.</summary>
    DateTimeOffset? BankObservedAt = null,
    /// <summary>Soma dos componentes individualizados (composição + pendentes + parcelas conhecidas + estimadas): o que o Saldo360 consegue listar.</summary>
    decimal LocalTotal = 0m,
    /// <summary>Diferença não individualizada = total bancário − <see cref="LocalTotal"/> (positiva ou negativa). Nula sem total bancário. Nunca vira lançamento nem é distribuída entre categorias.</summary>
    decimal? Undistributed = null,
    /// <summary>Provisão de consumo aplicada a esta fatura (já incluída em <c>Estimated</c> e, numa fatura aberta com total do banco, somada ao total informado, que ainda não tem o consumo futuro).</summary>
    decimal Provision = 0m)
{
    /// <summary>Pix pago com o cartão já contado como despesa na conta: está nos totais acima e só é descontado do consumo do orçamento.</summary>
    public InvoiceAlreadySpent AlreadySpent { get; init; } = InvoiceAlreadySpent.None;
    /// <summary>Estornos posteriores ao fechamento que abateram o valor a pagar desta fatura. Não é pagamento: <c>Obligation</c> e <c>Paid</c> não mudam, só <c>Remaining</c>.</summary>
    public decimal Credited { get; init; }
}

/// <summary>Obrigação consumida por Agenda, saldo projetado e Dashboard. Uma por fatura, mais uma por obrigação conhecida sem fatura.</summary>
public sealed record CardObligationItem(
    Guid CardId, Guid? PayerAccountId, DateOnly? DueDate, decimal Obligation, decimal Paid, decimal Remaining,
    ObligationKind Kind, InvoicePhase? Phase, Guid? InvoiceId, string? Competence,
    /// <summary>Origem do valor da fatura (total do banco ou projeção). Nula para obrigação conhecida sem fatura.</summary>
    ObligationBasis? Basis = null);

public sealed record CardCoverage(bool Complete, IReadOnlyList<string> Reasons);

public sealed record CardProjection(
    CardInfo Card, CardCycleSchedule Schedule, IReadOnlyList<CardInvoiceProjection> Invoices, IReadOnlyList<InstallmentChain> Chains,
    IReadOnlyList<CardObligationItem> Items, CardCoverage Coverage, IReadOnlyList<CardOccurrence>? Occurrences = null,
    /// <summary>Este cartão carrega a provisão de consumo dos cartões PF (a reserva alimentar do cenário não é somada de novo).</summary>
    bool HasConsumptionProvision = false)
{
    /// <summary>
    /// Só os motivos que afetam o valor do cartão numa competência (FINUX-07): um ciclo ainda incerto nas faturas futuras não torna parcial um mês já fechado pelo banco.
    /// <see cref="Coverage"/> continua descrevendo o cartão inteiro. Com <paramref name="includeEarlierOpen"/>, conta também a fatura anterior ainda em aberto, que pesa no saldo do mês.
    /// </summary>
    public CardCoverage CoverageIn(string competence, DateOnly today, bool includeEarlierOpen = false)
    {
        var month = Invoices.Where(i => i.Competence == competence).ToList();
        var past = string.CompareOrdinal(competence, today.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)) < 0;
        // Fatura fechada tem o total do banco. Sem fatura no mês, só o mês corrente ou futuro ainda pode mudar.
        var open = month.Count == 0 ? !past : month.Any(i => i.Phase != InvoicePhase.Closed);
        bool Applies(string reason) => reason switch
        {
            CardCoverageReasons.MissingPayerAccount => Items.Any(i => i.Competence == competence && i.Obligation > 0m),
            CardCoverageReasons.KnownWithoutDueDate => !past, // sem vencimento, não se sabe em qual mês a obrigação cai
            CardCoverageReasons.SyncAttention => open,
            CardCoverageReasons.NoBankHistory => !month.Any(i => i.Phase == InvoicePhase.Closed),
            _ => false, // os demais nascem das faturas (Flags)
        };
        var counted = includeEarlierOpen && !past ? Invoices.Where(i => i.Competence == competence || (string.CompareOrdinal(i.Competence, competence) < 0 && i.Remaining > 0m)) : month;
        var reasons = Coverage.Reasons.Where(Applies).Concat(counted.SelectMany(i => i.Flags)).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToList();
        return new(reasons.Count == 0, reasons);
    }
}

/// <summary>Ocorrência individual que compõe uma fatura ainda não fechada pelo banco (leitura): parcela conhecida ou estimada, compra pendente ou cobrança recorrente. Nada é gravado.</summary>
public sealed record CardOccurrence(
    Guid CardId, string Kind, string Key, string Description, decimal Amount, DateOnly Date, DateOnly Closing, DateOnly Due, string Competence, int? Number, int? Total, string Quality, Guid? CategoryId = null,
    /// <summary>Parte do valor que já é despesa na conta (Pix pago com o cartão).</summary>
    decimal AlreadySpent = 0m);

public static class CardCoverageReasons
{
    public const string AwaitingBankBill = "AwaitingBankBill";
    public const string UnprojectedInstallments = "UnprojectedInstallments";
    public const string AmbiguousInstallments = "AmbiguousInstallments";
    public const string WeakSchedule = "WeakSchedule";
    public const string MissingPayerAccount = "MissingPayerAccount";
    public const string KnownWithoutDueDate = "KnownWithoutDueDate";
    public const string SyncAttention = "SyncAttention";
    public const string NoBankHistory = "NoBankHistory";
}
