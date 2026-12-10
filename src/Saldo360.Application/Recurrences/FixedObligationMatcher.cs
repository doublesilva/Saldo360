using System.Globalization;
using System.Text;
using Saldo360.Domain.Categories;

namespace Saldo360.Application.Recurrences;

/// <summary>Movimentação bancária candidata a quitar uma obrigação mensal (apenas leitura: nunca é alterada).</summary>
public sealed record SettlementCandidate(Guid Id, Guid AccountId, CategoryType Type, string Description, decimal Amount, DateOnly Date);

/// <summary>Parcela de uma série de previsões avulsas já vinculada a uma movimentação: conta, tipo, série e descrição bancária normalizada que a quitou.</summary>
public sealed record ReconciledSeriesEvidence(Guid AccountId, CategoryType Type, string SeriesKey, string BankSignature);

/// <summary>
/// Regras de vínculo automático obrigação x movimentação. Valor igual NUNCA confirma sozinho: exige mesma conta, mesmo tipo, descrição compatível,
/// data dentro da janela da competência e valor esperado (exato; ou aproximado, se a obrigação é estimada). Só pares ÚNICOS em ambos os sentidos
/// são vinculados. A baixa de débito automático variável exige evidência adicional de identidade bancária.
/// </summary>
public static class FixedObligationMatcher
{
    public const decimal EstimateTolerance = 0.5m;
    public const int DaysBefore = 10;
    public const int DaysAfter = 20;
    private static readonly HashSet<string> Stop = ["PIX", "TED", "DOC", "PAGTO", "PAGAMENTO", "DEBITO", "COMPRA", "DE", "DA", "DO", "DOS", "DAS", "EM", "NO", "NA", "PARA", "COM", "REF"];

    public static bool Matches(FixedObligation o, SettlementCandidate t)
    {
        if (t.AccountId != o.AccountId || t.Type != o.Type || t.Amount <= 0m) return false;
        if (t.Date < o.DueDate.AddDays(-DaysBefore) || t.Date > o.DueDate.AddDays(DaysAfter)) return false;
        if (!DescriptionCompatible(o.Description, t.Description))
            return MatchesCasaSalsoPropertyTaxDebit(o, t);
        return o.IsEstimated
            ? o.PlannedAmount > 0m && Math.Abs(t.Amount - o.PlannedAmount) <= o.PlannedAmount * EstimateTolerance
            : Math.Abs(t.Amount - o.PlannedAmount) < 0.005m;
    }

    /// <summary>Débito automático com identidade bancária suficiente para aceitar variação do valor previsto.</summary>
    public static bool MatchesVariableAutomaticDebit(FixedObligation obligation, SettlementCandidate transaction, AutomaticDebitSettlementOptions options)
    {
        if (obligation.RecurrenceId is null || obligation.Type != CategoryType.Expense
            || transaction.AccountId != obligation.AccountId || transaction.Type != obligation.Type
            || transaction.Amount <= 0m || obligation.PlannedAmount <= 0m
            || Math.Abs(transaction.Date.DayNumber - obligation.DueDate.DayNumber) > options.EffectiveDateToleranceDays
            || Math.Abs(transaction.Amount - obligation.PlannedAmount) > obligation.PlannedAmount * options.EffectiveAmountTolerance)
            return false;

        var bankDescription = Normalize(transaction.Description);
        var obligationName = Normalize(StripCompetenceSuffix(obligation.Description));

        // Identidade observada no Itaú para a recorrência cadastrada apenas como Vivo.
        if (obligationName == "VIVO" && (bankDescription is "DEBITO AUTOMATICO DA VIVO RS 11186219" or "DA VIVO RS 11186219"))
            return true;

        return bankDescription.StartsWith("DEBITO AUTOMATICO ", StringComparison.Ordinal)
            && SharesStableIdentifier(obligation.Description, transaction.Description)
            && Tokens(obligationName).Intersect(Tokens(bankDescription), StringComparer.Ordinal)
                .Any(token => token is not ("AUTOMATICO" or "CONTA" or "FATURA"));
    }

    private static bool MatchesCasaSalsoPropertyTaxDebit(FixedObligation obligation, SettlementCandidate transaction)
    {
        const string bankDebit = "DEBITO AUTOMATICO DA PM P ALEGR 02584";
        const string obligationName = "IPTU CASA SALSO";
        const decimal estimatedAmountTolerance = 0.01m;
        var name = Normalize(obligation.Description);

        if (obligation.Type != CategoryType.Expense
            || !(name == obligationName || name.StartsWith(obligationName + " ", StringComparison.Ordinal))
            || Normalize(transaction.Description) != bankDebit) return false;

        var difference = Math.Abs(transaction.Amount - obligation.PlannedAmount);
        return obligation.IsEstimated
            ? obligation.PlannedAmount > 0m && difference <= obligation.PlannedAmount * estimatedAmountTolerance
            : difference < 0.005m;
    }

    public static bool DescriptionCompatible(string obligation, string transaction)
    {
        var wanted = Tokens(StripCompetenceSuffix(obligation));
        if (wanted.Count == 0) return false;
        var haystack = Normalize(transaction);
        var hits = wanted.Count(w => haystack.Contains(w, StringComparison.Ordinal));
        return hits >= 1 && hits / (decimal)wanted.Count >= 0.6m;
    }

    /// <summary>Identificador estável embutido nas duas descrições (sequência de pelo menos 6 dígitos, como o número da instalação ou do contrato): evidência de identidade além do nome.</summary>
    public static bool SharesStableIdentifier(string a, string b)
    {
        var ids = System.Text.RegularExpressions.Regex.Matches(a, @"\d{6,}").Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        return ids.Count > 0 && System.Text.RegularExpressions.Regex.Matches(b, @"\d{6,}").Any(m => ids.Contains(m.Value));
    }

    public const int SeriesMinimumMonths = 3;
    public const int SeriesDayTolerance = 5;
    public const decimal SeriesAmountTolerance = 0.01m;

    /// <summary>
    /// Evidência histórica da série: a movimentação se repete há pelo menos <see cref="SeriesMinimumMonths"/> meses distintos, anteriores, na mesma conta e tipo, com valor idêntico, descrição normalizada idêntica
    /// e dia do mês próximo. Sozinha NÃO quita (exige a janela, a descrição compartilhando ao menos uma palavra significativa da obrigação e o valor a até 1% do esperado): é o que permite quitar uma
    /// obrigação cadastrada com valor arredondado e nome resumido quando o banco sempre cobra o mesmo valor com a mesma descrição.
    /// </summary>
    public static bool MatchesWithSeries(FixedObligation o, SettlementCandidate t, IReadOnlyList<SettlementCandidate> history)
    {
        if (t.AccountId != o.AccountId || t.Type != o.Type || t.Amount <= 0m || o.PlannedAmount <= 0m) return false;
        if (t.Date < o.DueDate.AddDays(-DaysBefore) || t.Date > o.DueDate.AddDays(DaysAfter)) return false;
        if (Math.Abs(t.Amount - o.PlannedAmount) > o.PlannedAmount * SeriesAmountTolerance) return false;
        var wanted = Tokens(StripCompetenceSuffix(o.Description)); var haystack = Normalize(t.Description);
        if (wanted.Count == 0 || !wanted.Any(w => haystack.Contains(w, StringComparison.Ordinal))) return false;
        var signature = Normalize(t.Description);
        var months = history.Where(h => h.Id != t.Id && h.AccountId == t.AccountId && h.Type == t.Type && h.Amount == t.Amount && h.Date < t.Date && Normalize(h.Description) == signature
                && Math.Abs(h.Date.Day - t.Date.Day) <= SeriesDayTolerance)
            .Select(h => (h.Date.Year, h.Date.Month)).Distinct().Count();
        return months >= SeriesMinimumMonths;
    }

    /// <summary>Pares com correspondência única nos dois sentidos (uma movimentação quita no máximo uma obrigação; uma obrigação, no máximo um pagamento).</summary>
    public static IReadOnlyList<(FixedObligation Obligation, SettlementCandidate Transaction)> UniquePairs(IReadOnlyList<FixedObligation> obligations, IReadOnlyList<SettlementCandidate> transactions,
        IReadOnlyList<SettlementCandidate>? history = null, AutomaticDebitSettlementOptions? automaticDebits = null)
    {
        var edges = obligations.SelectMany(o => transactions.Where(t =>
            Matches(o, t)
            || automaticDebits is not null && o.AmountSource != ObligationAmountSource.Confirmed && MatchesVariableAutomaticDebit(o, t, automaticDebits)
            || history is not null && MatchesWithSeries(o, t, history)).Select(t => (o, t))).ToList();
        return edges.Where(e => edges.Count(x => ReferenceEquals(x.o, e.o)) == 1 && edges.Count(x => x.t.Id == e.t.Id) == 1).ToList();
    }

    /// <summary>
    /// Previsão avulsa (sem recorrência) quitada por movimentação JÁ importada, só com evidência forte de identidade: identificador estável comum às duas
    /// descrições ou uma parcela da mesma série (<see cref="SeriesKey"/>) já vinculada a uma movimentação com a mesma descrição bancária na mesma conta.
    /// Exige ainda a janela da competência e o valor a até <see cref="SeriesAmountTolerance"/> do previsto. Descrição parecida e valor igual NÃO bastam.
    /// </summary>
    public static bool MatchesPlainPlanned(FixedObligation o, SettlementCandidate t, IReadOnlyCollection<ReconciledSeriesEvidence> evidence)
    {
        if (o.RecurrenceId is not null || o.PlannedTransactionId is null) return false;
        if (t.AccountId != o.AccountId || t.Type != o.Type || t.Amount <= 0m || o.PlannedAmount <= 0m) return false;
        if (t.Date < o.DueDate.AddDays(-DaysBefore) || t.Date > o.DueDate.AddDays(DaysAfter)) return false;
        if (Math.Abs(t.Amount - o.PlannedAmount) > o.PlannedAmount * SeriesAmountTolerance) return false;
        if (SharesStableIdentifier(o.Description, t.Description)) return true;
        var key = SeriesKey(o.Description);
        var bank = BankSignature(t.Description);
        return key.Length > 0 && evidence.Any(e => e.AccountId == o.AccountId && e.Type == o.Type && e.SeriesKey == key && e.BankSignature == bank);
    }

    /// <summary>Pares únicos nos dois sentidos para previsões avulsas (<see cref="MatchesPlainPlanned"/>).</summary>
    public static IReadOnlyList<(FixedObligation Obligation, SettlementCandidate Transaction)> UniquePlainPairs(IReadOnlyList<FixedObligation> obligations,
        IReadOnlyList<SettlementCandidate> transactions, IReadOnlyCollection<ReconciledSeriesEvidence> evidence)
    {
        var edges = obligations.SelectMany(o => transactions.Where(t => MatchesPlainPlanned(o, t, evidence)).Select(t => (o, t))).ToList();
        return edges.Where(e => edges.Count(x => ReferenceEquals(x.o, e.o)) == 1 && edges.Count(x => x.t.Id == e.t.Id) == 1).ToList();
    }

    /// <summary>
    /// Identidade de uma série de previsões avulsas: a descrição normalizada sem números, sufixo de competência e marcadores de parcela/estimativa.
    /// "IPTU Casa Salso — parcela 2/3 (estimada)" e "IPTU Casa Salso — parcela 1/3" pertencem à série "IPTU CASA SALSO".
    /// </summary>
    public static string SeriesKey(string description) =>
        string.Join(' ', Normalize(StripCompetenceSuffix(description)).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !w.All(char.IsDigit) && !SeriesMarkers.Contains(w)));

    /// <summary>Descrição bancária normalizada (maiúsculas, sem acentos e pontuação), usada para comparar a mesma origem de cobrança.</summary>
    public static string BankSignature(string description) => Normalize(description);

    private static readonly HashSet<string> SeriesMarkers = ["PARCELA", "PARC", "DE", "ESTIMADA", "ESTIMADO", "ESTIMATIVA"];

    /// <summary>Remove o sufixo administrativo de competência ("DMAE — outubro/2026", "CEEE - 10/2026"), que nunca consta na descrição bancária.</summary>
    private static string StripCompetenceSuffix(string text)
    {
        var plain = new string(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        return CompetenceSuffix.Replace(plain, "");
    }

    private static readonly System.Text.RegularExpressions.Regex CompetenceSuffix = new(
        @"[\s\-–—:|]*\b(?:jan(?:eiro)?|fev(?:ereiro)?|mar(?:co)?|abr(?:il)?|mai(?:o)?|jun(?:ho)?|jul(?:ho)?|ago(?:sto)?|set(?:embro)?|out(?:ubro)?|nov(?:embro)?|dez(?:embro)?|\d{1,2})\s*[/\-]\s*\d{2,4}\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static List<string> Tokens(string text) =>
        Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3 && !Stop.Contains(w) && !w.All(char.IsDigit)).Distinct().ToList();

    private static string Normalize(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
