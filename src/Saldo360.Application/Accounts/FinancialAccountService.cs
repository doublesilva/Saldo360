using Saldo360.Application.Workspaces;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.Accounts;

/// <summary>
/// Contas do workspace pessoal. Somente o proprietário pode consultar, cadastrar e editar.
/// Workspace vem da rota, autoria vem da sessão; participação familiar não concede acesso.
/// </summary>
public sealed class FinancialAccountService(
    IFinancialWorkspaceRepository workspaces,
    IFinancialAccountRepository accounts,
    TimeProvider timeProvider,
    Saldo360.Application.Calendar.IFinancialCalendarBalanceRepository calendarBalances)
{
    private const string ResponsibleField = "responsibleUserId";
    private const string InvalidResponsible = "Responsável inválido.";
    private const string PrimaryField = "isPrimary";
    private const string ReplacementField = "replacementPrimaryAccountId";
    private const string PrimaryMustBeBank = "Somente uma conta bancária (corrente ou poupança) ativa pode ser a conta principal.";
    private const string PrimaryNeedsReplacement =
        "Esta é a conta principal. Informe a conta substituta (replacementPrimaryAccountId) ou remova a condição de principal (isPrimary=false) antes de desativá-la.";

    public async Task<AccountResult> CreateAsync(Guid workspaceId, Guid userId, AccountInput input, CancellationToken cancellationToken)
    {
        if (!await IsParticipantAsync(workspaceId, userId, cancellationToken))
        {
            return AccountResult.NotFound;
        }

        var (details, errors) = await ValidateAsync(workspaceId, input, cancellationToken);
        if (input.IsPrimary == true && details is not null && !FinancialAccount.IsBankType(details.Type))
        {
            errors[PrimaryField] = [PrimaryMustBeBank];
            details = null;
        }

        if (details is null)
        {
            return AccountResult.Invalid(errors);
        }

        var account = FinancialAccount.Create(workspaceId, details, userId, timeProvider.GetUtcNow());
        return await accounts.RunExclusiveAsync(workspaceId, async () =>
        {
            await accounts.AddAsync(account, cancellationToken);
            if (input.IsPrimary == true)
            {
                await MakePrimaryAsync(workspaceId, account, cancellationToken);
            }

            return AccountResult.Ok((await accounts.GetAsync(workspaceId, account.Id, cancellationToken))!);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<FinancialAccountDto>?> ListAsync(
        Guid workspaceId, Guid userId, bool includeInactive, CancellationToken cancellationToken) =>
        await IsParticipantAsync(workspaceId, userId, cancellationToken)
            ? await accounts.ListAsync(workspaceId, includeInactive, cancellationToken)
            : null;

    /// <summary>Entradas e saídas de cada conta no mês (inclusive contas inativas com movimento), calculadas no servidor.</summary>
    public async Task<AccountFlowsDto?> GetFlowsAsync(Guid workspaceId, Guid userId, DateOnly month, CancellationToken cancellationToken)
    {
        if (!await IsParticipantAsync(workspaceId, userId, cancellationToken)) return null;
        var first = new DateOnly(month.Year, month.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var list = await accounts.ListAsync(workspaceId, true, cancellationToken);
        var flows = new List<AccountFlowDto>();
        foreach (var account in list)
        {
            var totals = await accounts.SumMovementsAsync(workspaceId, account.Id, first, last, cancellationToken);
            if (!account.IsActive && totals is { Income: 0m, Expense: 0m, TransferIn: 0m, TransferOut: 0m }) continue;
            flows.Add(new(account.Id, account.Name, account.IsActive, totals.Income, totals.Expense, totals.TransferIn, totals.TransferOut, totals.Refunds, totals.NonRevenue,
                totals.PjRepasse));
        }
        // Conjunto de todas as contas: cada transferência tem origem e destino dentro dele, então só é informada (cada uma é contada uma vez, no destino). O repasse PJ → PF,
        // receita na conta PF sozinha, aqui volta a ser transferência interna: a receita do conjunto é a que entrou na PJ.
        return new(first, last, flows, flows.Sum(f => f.Income - f.PjRepasse), flows.Sum(f => f.Expense), flows.Sum(f => f.TransfersReceived + f.PjRepasse), flows.Sum(f => f.Refunds));
    }

    /// <summary>
    /// Abertura e totais efetivos de cada conta no período [first, last], num único snapshot. Abertura = saldo no INÍCIO de <paramref name="first"/> (saldo inicial efetivo +
    /// movimentos anteriores); sem saldo inicial ou antes da referência é indisponível com o motivo, nunca zero. Conta inativa só aparece se tiver movimento ou saldo.
    /// </summary>
    public async Task<IReadOnlyList<AccountPeriodCashDto>?> GetPeriodCashAsync(Guid workspaceId, Guid userId, DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        if (!await IsParticipantAsync(workspaceId, userId, cancellationToken)) return null;
        return await accounts.ReadConsistentAsync<IReadOnlyList<AccountPeriodCashDto>>(async () =>
        {
            var result = new List<AccountPeriodCashDto>();
            foreach (var account in await accounts.ListAsync(workspaceId, true, cancellationToken))
            {
                decimal? opening = null; string? reason = null; DateOnly? reference = null;
                if (await accounts.GetOpeningBalanceAsync(workspaceId, account.Id, cancellationToken) is not { Amount: { } amount, Date: { } date }) reason = "OpeningBalanceNotConfigured";
                else if (first < date) { reason = "BeforeOpeningBalanceDate"; reference = date; }
                else
                {
                    reference = date;
                    if (first == date) opening = amount;
                    else
                    {
                        var before = await accounts.SumMovementsAsync(workspaceId, account.Id, date, first.AddDays(-1), cancellationToken);
                        opening = FinancialBalanceCalculator.ApplyMovements(amount, before.Income, before.Expense, before.TransferIn, before.TransferOut);
                    }
                }
                var totals = await accounts.SumMovementsAsync(workspaceId, account.Id, first, last, cancellationToken);
                var empty = totals is { Income: 0m, Expense: 0m, TransferIn: 0m, TransferOut: 0m };
                if (!account.IsActive && empty && (opening is null || opening == 0m)) continue;
                result.Add(new(account.Id, account.Name, account.IsActive, account.FinancialScope.ToString(), opening, reason, reference, totals));
            }
            return result;
        }, cancellationToken);
    }

    public async Task<FinancialAccountDto?> GetAsync(Guid workspaceId, Guid accountId, Guid userId, CancellationToken cancellationToken) =>
        await IsParticipantAsync(workspaceId, userId, cancellationToken)
            ? await accounts.GetAsync(workspaceId, accountId, cancellationToken)
            : null;

    /// <summary>
    /// Atualiza campos cadastrais e situação. Família, criador, moeda e data de criação não mudam. A conta principal só pode ser
    /// desativada (ou deixar de ser bancária) junto com uma substituta ou com a remoção explícita da condição de principal.
    /// </summary>
    public async Task<AccountResult> UpdateAsync(
        Guid workspaceId, Guid accountId, Guid userId, AccountInput input, bool? isActive, CancellationToken cancellationToken)
    {
        if (!await IsParticipantAsync(workspaceId, userId, cancellationToken))
        {
            return AccountResult.NotFound;
        }

        var (details, errors) = await ValidateAsync(workspaceId, input, cancellationToken);
        if (isActive is null)
        {
            errors["isActive"] = ["Informe se a conta está ativa."];
        }

        if (details is null || isActive is null)
        {
            return AccountResult.Invalid(errors);
        }

        return await accounts.RunExclusiveAsync(workspaceId, async () =>
        {
            if (await accounts.FindAsync(workspaceId, accountId, cancellationToken) is not { } account)
            {
                return AccountResult.NotFound;
            }

            var stillEligible = isActive.Value && FinancialAccount.IsBankType(details.Type);
            var leaving = account.IsPrimary && !stillEligible;
            FinancialAccount? replacement = null;
            if (leaving && input.IsPrimary != false && input.ReplacementPrimaryAccountId is null)
            {
                return AccountResult.Invalid(new Dictionary<string, string[]> { ["isActive"] = [PrimaryNeedsReplacement] });
            }

            if (input.IsPrimary == true && !stillEligible)
            {
                return AccountResult.Invalid(new Dictionary<string, string[]> { [PrimaryField] = [PrimaryMustBeBank] });
            }

            if (input.ReplacementPrimaryAccountId is { } replacementId)
            {
                if (!leaving || input.IsPrimary is not null)
                {
                    return AccountResult.Invalid(new Dictionary<string, string[]> { [ReplacementField] = ["A substituta só vale ao desativar a conta principal."] });
                }

                replacement = replacementId == accountId ? null : await accounts.FindAsync(workspaceId, replacementId, cancellationToken);
                if (replacement is not { IsEligiblePayer: true })
                {
                    return AccountResult.Invalid(new Dictionary<string, string[]> { [ReplacementField] = ["A substituta precisa ser outra conta bancária ativa do orçamento."] });
                }
            }

            var becomesPrimary = input.IsPrimary == true && !account.IsPrimary;
            if (becomesPrimary)
            {
                // A principal anterior é desmarcada e gravada antes da nova, para respeitar o índice único.
                await ClearCurrentPrimaryAsync(workspaceId, account.Id, cancellationToken);
            }

            if (leaving || input.IsPrimary == false)
            {
                account.ClearPrimary();
            }

            account.Update(details, isActive.Value);
            await accounts.SaveChangesAsync(cancellationToken);
            if (becomesPrimary)
            {
                account.MarkPrimary();
                await accounts.SaveChangesAsync(cancellationToken);
            }
            else if (replacement is not null)
            {
                replacement.MarkPrimary();
                await accounts.SaveChangesAsync(cancellationToken);
            }

            return AccountResult.Ok((await accounts.GetAsync(workspaceId, account.Id, cancellationToken))!);
        }, cancellationToken);
    }

    /// <summary>
    /// Define a conta como a principal do orçamento, substituindo a anterior de forma atômica. Só conta bancária ativa. Não altera saldo,
    /// movimentações nem a conta pagadora dos cartões. Idempotente para a conta que já é a principal.
    /// </summary>
    public async Task<AccountResult> SetPrimaryAsync(Guid workspaceId, Guid accountId, Guid userId, CancellationToken cancellationToken)
    {
        if (!await IsParticipantAsync(workspaceId, userId, cancellationToken))
        {
            return AccountResult.NotFound;
        }

        return await accounts.RunExclusiveAsync(workspaceId, async () =>
        {
            if (await accounts.FindAsync(workspaceId, accountId, cancellationToken) is not { } account)
            {
                return AccountResult.NotFound;
            }

            if (!account.IsEligiblePayer)
            {
                return AccountResult.Invalid(new Dictionary<string, string[]> { [PrimaryField] = [PrimaryMustBeBank] });
            }

            if (!account.IsPrimary)
            {
                await MakePrimaryAsync(workspaceId, account, cancellationToken);
            }

            return AccountResult.Ok((await accounts.GetAsync(workspaceId, account.Id, cancellationToken))!);
        }, cancellationToken);
    }

    /// <summary>Remove explicitamente a condição de conta principal (o orçamento fica sem principal). Idempotente.</summary>
    public async Task<AccountResult> ClearPrimaryAsync(Guid workspaceId, Guid accountId, Guid userId, CancellationToken cancellationToken)
    {
        if (!await IsParticipantAsync(workspaceId, userId, cancellationToken))
        {
            return AccountResult.NotFound;
        }

        return await accounts.RunExclusiveAsync(workspaceId, async () =>
        {
            if (await accounts.FindAsync(workspaceId, accountId, cancellationToken) is not { } account)
            {
                return AccountResult.NotFound;
            }

            if (account.IsPrimary)
            {
                account.ClearPrimary();
                await accounts.SaveChangesAsync(cancellationToken);
            }

            return AccountResult.Ok((await accounts.GetAsync(workspaceId, account.Id, cancellationToken))!);
        }, cancellationToken);
    }

    private async Task MakePrimaryAsync(Guid workspaceId, FinancialAccount account, CancellationToken cancellationToken)
    {
        await ClearCurrentPrimaryAsync(workspaceId, account.Id, cancellationToken);
        account.MarkPrimary();
        await accounts.SaveChangesAsync(cancellationToken);
    }

    private async Task ClearCurrentPrimaryAsync(Guid workspaceId, Guid exceptAccountId, CancellationToken cancellationToken)
    {
        if (await accounts.FindPrimaryAsync(workspaceId, cancellationToken) is { } current && current.Id != exceptAccountId)
        {
            current.ClearPrimary();
            await accounts.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Saldo realizado no fechamento de <paramref name="asOf"/> (padrão: hoje em America/Sao_Paulo). Data futura é
    /// recusada. Sem saldo inicial, ou antes da data de referência, devolve indisponível (nunca zero). Conta
    /// inativa também é consultável. As somas vêm agregadas do banco; aqui só se combina em decimal.
    /// </summary>
    public async Task<BalanceResult> GetBalanceAsync(
        Guid workspaceId, Guid accountId, Guid userId, DateOnly? asOf, CancellationToken cancellationToken)
    {
        if (!await IsParticipantAsync(workspaceId, userId, cancellationToken))
        {
            return new BalanceResult(BalanceAccess.NotFound, null, null);
        }

        var today = BusinessCalendar.Today(timeProvider.GetUtcNow());
        var date = asOf ?? today;
        if (date > today)
        {
            return new BalanceResult(BalanceAccess.Invalid, null, new Dictionary<string, string[]>
            {
                ["asOf"] = ["A data não pode ser futura: o saldo realizado só considera movimentações já ocorridas."],
            });
        }

        var balance = await accounts.ReadConsistentAsync(
            () => ReadBalanceAsync(workspaceId, accountId, date, cancellationToken), cancellationToken);
        return balance is null
            ? new BalanceResult(BalanceAccess.NotFound, null, null)
            : new BalanceResult(BalanceAccess.Allowed, balance, null);
    }

    /// <summary>
    /// Saldo projetado até <paramref name="through"/> (hoje ou futuro), pelo MESMO motor da Agenda e da Visão Geral (<see cref="Saldo360.Application.Calendar.FinancialCalendarBalanceService"/>):
    /// saldo realizado de hoje + previsões pendentes, débitos agendados no banco sem previsão, faturas dos cartões (o valor agendado no banco substitui a
    /// estimativa) e parcelas de dívida. Despesa vencida cujo débito o banco já agendou não é vencida: entra na data do banco, entre as previstas.
    /// Data-base = hoje em America/Sao_Paulo, capturada uma vez; tudo num único snapshot do banco. Saldo realizado indisponível → valores nulos, com o motivo.
    /// </summary>
    public async Task<ProjectionResult> GetProjectionAsync(
        Guid workspaceId, Guid accountId, Guid userId, DateOnly through, CancellationToken cancellationToken)
    {
        if (!await IsParticipantAsync(workspaceId, userId, cancellationToken))
        {
            return new ProjectionResult(BalanceAccess.NotFound, null, null);
        }

        var baseDate = BusinessCalendar.Today(timeProvider.GetUtcNow());
        if (through < baseDate)
        {
            return new ProjectionResult(BalanceAccess.Invalid, null, new Dictionary<string, string[]>
            {
                ["through"] = ["A data-alvo deve ser hoje ou futura: a projeção parte do saldo realizado de hoje."],
            });
        }

        var projection = await accounts.ReadConsistentAsync<AccountProjectionDto?>(async () =>
        {
            if (await ReadBalanceAsync(workspaceId, accountId, baseDate, cancellationToken) is not { } balance)
            {
                return null;
            }

            if (balance.Balance is not { } realized)
            {
                return new AccountProjectionDto(
                    accountId, baseDate, through, null, null, null, null, null, null, balance.UnavailableReason);
            }

            if (await calendarBalances.ReadAsync(workspaceId, accountId, through, baseDate, cancellationToken) is not { } snapshot)
            {
                return null;
            }

            var balances = Saldo360.Application.Calendar.FinancialCalendarBalanceService.CalculateBalances(
                new Saldo360.Application.Calendar.FinancialCalendarBalanceQuery(baseDate, through, accountId), baseDate, snapshot);
            if (balances.Days.Count == 0 || balances.Days[^1].ClosingBalance is not { } projected)
            {
                return new AccountProjectionDto(
                    accountId, baseDate, through, realized, null, null, null, null, null, balances.UnavailableReason ?? BalanceUnavailableReason.OpeningBalanceNotConfigured);
            }

            // Previsões e parcelas de dívida (as faturas dos cartões ficam à parte, em CreditCardOutstanding).
            var pending = (snapshot.Pending ?? []).Concat(snapshot.DebtObligations ?? []).Where(row => row.Date <= through).ToList();
            var overdue = pending.Where(row => row.Date < baseDate).ToList();
            var planned = pending.Where(row => row.Date >= baseDate).ToList();
            return new AccountProjectionDto(
                accountId, baseDate, through, realized, overdue.Sum(row => row.Income), overdue.Sum(row => row.Expense),
                planned.Sum(row => row.Income), planned.Sum(row => row.Expense), projected, null,
                balances.CreditCardOutstanding ?? 0m, balances.CreditCardProjectionComplete && balances.DebtProjectionComplete);
        }, cancellationToken);

        return projection is null
            ? new ProjectionResult(BalanceAccess.NotFound, null, null)
            : new ProjectionResult(BalanceAccess.Allowed, projection, null);
    }

    /// <summary>
    /// Saldo realizado no fechamento de <paramref name="date"/> (chamar dentro de ReadConsistentAsync). null = conta
    /// inexistente na família. Sem saldo inicial ou antes da referência: indisponível (nunca zero).
    /// </summary>
    private async Task<AccountBalanceDto?> ReadBalanceAsync(
        Guid workspaceId, Guid accountId, DateOnly date, CancellationToken cancellationToken)
    {
        var account = await accounts.GetAsync(workspaceId, accountId, cancellationToken);
        if (account is null) return null;
        if (await accounts.GetOpeningBalanceAsync(workspaceId, accountId, cancellationToken) is not { } opening)
        {
            return null;
        }

        if (opening is not { Amount: { } amount, Date: { } referenceDate })
        {
            return Unavailable(BalanceUnavailableReason.OpeningBalanceNotConfigured);
        }

        if (date < referenceDate)
        {
            return Unavailable(BalanceUnavailableReason.BeforeOpeningBalanceDate);
        }

        var totals = await accounts.SumMovementsAsync(workspaceId, accountId, referenceDate, date, cancellationToken);
        var balance = FinancialBalanceCalculator.ApplyMovements(
            amount, totals.Income, totals.Expense, totals.TransferIn, totals.TransferOut);
        var limit = account.EffectiveOverdraftLimit;
        var used = OverdraftUse.Used(balance);
        return new AccountBalanceDto(
            accountId, date, amount, referenceDate, totals.Income, totals.Expense, totals.TransferIn, totals.TransferOut,
            balance, null, opening.Source, limit, used, OverdraftUse.Available(limit, used), OverdraftUse.Excess(limit, used), account.OverdraftLimitSource);

        AccountBalanceDto Unavailable(BalanceUnavailableReason reason) =>
            new(accountId, date, opening.Amount, opening.Date, null, null, null, null, null, reason, opening.Source, account.EffectiveOverdraftLimit, OverdraftLimitSource: account.OverdraftLimitSource);
    }

    private async Task<bool> IsParticipantAsync(Guid workspaceId, Guid userId, CancellationToken cancellationToken) =>
        await workspaces.GetOwnerRoleAsync(workspaceId, userId, cancellationToken) is not null;

    private async Task<(AccountDetails? Details, Dictionary<string, string[]> Errors)> ValidateAsync(
        Guid workspaceId, AccountInput input, CancellationToken cancellationToken)
    {
        var details = AccountDetails.TryCreate(
            input.Name, input.Institution, input.Type, input.FinancialScope, input.ResponsibleUserId,
            input.OpeningBalance, input.OpeningBalanceDate, input.OverdraftLimit, out var errors, input.OverdraftMonthlyRate, input.OverdraftInterestDay);

        // Responsável precisa ser vínculo desta família. A mensagem não diz se o Id existe em outra.
        if (input.ResponsibleUserId is { } memberId && !errors.ContainsKey(ResponsibleField)
            && !await accounts.IsWorkspaceOwnerAsync(workspaceId, memberId, cancellationToken))
        {
            errors[ResponsibleField] = [InvalidResponsible];
            details = null;
        }

        return (details, errors);
    }
}
