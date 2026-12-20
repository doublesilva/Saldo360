using System.Globalization;
using Saldo360.Domain.Planning;

namespace Saldo360.Application.MonthlyPlan;

public sealed partial class MonthlyPlanService
{
    // ---- Histórico -------------------------------------------------------------------------------------------------------------------------

    /// <summary>Alterações do planejamento da competência (linhas e limites), da mais recente para a mais antiga. <paramref name="subjectId"/> restringe a um item.</summary>
    public async Task<MonthlyPlanResult<IReadOnlyList<PlanHistoryDto>>> HistoryAsync(Guid workspaceId, Guid userId, string? competence, Guid? subjectId, CancellationToken ct)
    {
        if (!await IsParticipantAsync(workspaceId, userId, ct)) return MonthlyPlanResult<IReadOnlyList<PlanHistoryDto>>.NotFound;
        if (!TryMonth(competence, out var month)) return MonthlyPlanResult<IReadOnlyList<PlanHistoryDto>>.Invalid("competence", "Use uma competência válida no formato yyyy-MM.");
        var entries = await repository.HistoryAsync(workspaceId, month, subjectId, HistoryLimit, ct);
        return MonthlyPlanResult<IReadOnlyList<PlanHistoryDto>>.Ok(entries.Select(e => new PlanHistoryDto(e.Id, Key(e.Competence), e.Subject.ToString(), e.SubjectId, e.Action.ToString(), e.Label,
            e.PreviousAmount is { } p ? MonthlyPlanCalculator.Cents(p) : null, e.NewAmount is { } n ? MonthlyPlanCalculator.Cents(n) : null, e.Note, e.UserId, e.At)).ToList());
    }

    // ---- Cópia do mês anterior -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Copia as linhas do planejamento de uma competência para outra, mediante confirmação explícita. Nunca copia lançamentos realizados, previsões, faturas nem metas:
    /// as metas são do Orçamento e já valem nos meses seguintes pelo orçamento padrão (FINUX-45). O destino não pode ter linhas ativas (nada é duplicado nem sobrescrito).
    /// Linhas em conta ou categoria inativa são puladas. Receitas por hora são recalculadas pelo calendário do mês de destino (dias faturáveis limitados aos dias úteis).
    /// </summary>
    public async Task<MonthlyPlanResult<CopyPlanResultDto>> CopyAsync(Guid workspaceId, Guid userId, CopyPlanRequest request, CancellationToken ct)
    {
        if (!await IsParticipantAsync(workspaceId, userId, ct)) return MonthlyPlanResult<CopyPlanResultDto>.NotFound;
        if (!request.Confirm) return MonthlyPlanResult<CopyPlanResultDto>.Invalid("confirm", "Confirme a cópia do planejamento.");
        if (!TryMonth(request.FromCompetence, out var from)) return MonthlyPlanResult<CopyPlanResultDto>.Invalid("fromCompetence", "Use uma competência de origem válida no formato yyyy-MM.");
        if (!TryMonth(request.ToCompetence, out var to)) return MonthlyPlanResult<CopyPlanResultDto>.Invalid("toCompetence", "Use uma competência de destino válida no formato yyyy-MM.");
        if (from == to) return MonthlyPlanResult<CopyPlanResultDto>.Invalid("toCompetence", "A competência de destino deve ser diferente da de origem.");

        var source = await repository.LoadAsync(workspaceId, from, from, ct);
        if (source.Lines.Count == 0) return MonthlyPlanResult<CopyPlanResultDto>.Invalid("fromCompetence", "A competência de origem não tem linhas de planejamento.");
        var destination = await repository.LoadAsync(workspaceId, to, to, ct);
        if (destination.Lines.Count > 0) return MonthlyPlanResult<CopyPlanResultDto>.Conflict("A competência de destino já tem linhas de planejamento; nada foi copiado.");

        var now = time.GetUtcNow();
        var all = (await accounts.ListAsync(workspaceId, true, ct)).ToDictionary(a => a.Id);
        var business = MonthlyPlanCalculator.CountDays(to, await NonWorkingAsync(workspaceId, to, ct)).BusinessDays;
        var lines = new List<FinancialPlanLine>(); var history = new List<FinancialPlanHistoryEntry>(); var adjusted = new List<Guid>(); var skippedLines = 0;
        var note = "Copiado de " + Key(from);
        foreach (var l in source.Lines)
        {
            bool Active(Guid? id) => id is not { } value || (all.TryGetValue(value, out var a) && a.IsActive);
            var categoryOk = l.CategoryId is not { } cid || (await budgetRepository.GetCategoryAsync(workspaceId, cid, ct)) is { IsActive: true };
            if (!Active(l.AccountId) || !Active(l.DestinationAccountId) || !categoryOk) { skippedLines++; continue; }

            var amount = l.Amount; var days = l.BillableDays; var clamped = false;
            if (l is { HourlyRate: { } rate, HoursPerDay: { } hours, BillableDays: { } sourceDays })
            {
                if (business == 0) { skippedLines++; continue; }
                days = Math.Min(sourceDays, business); clamped = days != sourceDays;
                amount = MonthlyPlanCalculator.HourlyAmount(rate, hours, days.Value);
            }
            DateOnly? expected = l.ExpectedDate is { } date ? new DateOnly(to.Year, to.Month, Math.Min(date.Day, DateTime.DaysInMonth(to.Year, to.Month))) : null;
            var copy = FinancialPlanLine.Create(workspaceId, to, new PlanLineDetails(l.Kind, l.Nature, l.Description, l.AccountId, l.DestinationAccountId, l.CategoryId, amount, expected, l.HourlyRate, l.HoursPerDay, days),
                userId, now, l.Id);
            lines.Add(copy);
            if (clamped) adjusted.Add(copy.Id);
            history.Add(FinancialPlanHistoryEntry.Create(workspaceId, to, PlanHistorySubject.Line, copy.Id, PlanHistoryAction.Copied, copy.Description, null, copy.Amount, note, userId, now));
        }

        if (lines.Count == 0) return MonthlyPlanResult<CopyPlanResultDto>.Conflict("Nada a copiar: as linhas de origem não podem ser aplicadas ao destino.");

        if (!await repository.ApplyCopyAsync(new(lines, history), ct)) return MonthlyPlanResult<CopyPlanResultDto>.Conflict("O planejamento de destino foi alterado durante a cópia; tente novamente.");
        return MonthlyPlanResult<CopyPlanResultDto>.Ok(new(Key(from), Key(to), lines.Count, skippedLines, adjusted));
    }
}
