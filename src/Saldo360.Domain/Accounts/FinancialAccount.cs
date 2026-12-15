using Saldo360.Domain.Common;

namespace Saldo360.Domain.Accounts;

/// <summary>
/// Conta financeira usada pela família (corrente, poupança ou dinheiro), PF ou PJ.
/// Sem responsável, é uma conta conjunta. Todas as contas são visíveis a todos os integrantes:
/// o responsável não define privacidade. Não guarda agência, número nem credenciais bancárias,
/// e não é excluída fisicamente (só desativada).
/// <para>
/// O saldo inicial é opcional: valor e data de referência existem juntos ou não existem. O valor é o
/// saldo no INÍCIO da data de referência, antes de qualquer movimentação desse dia (ver
/// docs/saldo-inicial.md). Não é o saldo atual.
/// </para>
/// </summary>
public sealed class FinancialAccount : Entity
{
    public const int NameMaxLength = 100;
    public const int InstitutionMaxLength = 100;

    /// <summary>Única moeda suportada nesta etapa.</summary>
    public const string DefaultCurrency = "BRL";

    private FinancialAccount()
    {
        Name = string.Empty;
        Currency = DefaultCurrency;
    }

    public Guid WorkspaceId { get; private init; }

    public string Name { get; private set; }

    public string? Institution { get; private set; }

    public AccountType Type { get; private set; }

    public FinancialScope Scope { get; private set; }

    /// <summary>Usuário responsável opcional, sem dependência de participação familiar.</summary>
    public Guid? ResponsibleUserId { get; private set; }

    /// <summary>Saldo no início de <see cref="OpeningBalanceDate"/>; pode ser negativo. Null = não informado.</summary>
    public decimal? OpeningBalance { get; private set; }

    /// <summary>Data de referência do saldo inicial (sem horário). Null se e somente se o saldo for null.</summary>
    public DateOnly? OpeningBalanceDate { get; private set; }

    /// <summary>Limite de cheque especial informado pelo usuário. Null = desconhecido; zero = explicitamente sem limite.</summary>
    public decimal? OverdraftLimit { get; private set; }

    /// <summary>Taxa de juros do cheque especial, em % ao mês (8 = 8% a.m.). Null = desconhecida: os encargos futuros não são estimados.</summary>
    public decimal? OverdraftMonthlyRate { get; private set; }

    /// <summary>Dia do mês em que o banco debita os juros do cheque especial (1 a 28). Existe junto com a taxa.</summary>
    public int? OverdraftInterestDay { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>
    /// Conta principal do orçamento (T09.3.3): no máximo uma por workspace, sempre bancária (corrente ou poupança) e ativa. É só a
    /// seleção padrão das telas financeiras: não é origem obrigatória de pagamentos e não altera saldo nem movimentação.
    /// </summary>
    public bool IsPrimary { get; private set; }

    public string Currency { get; private init; }

    public DateTimeOffset CreatedAt { get; private init; }

    public Guid CreatedByUserId { get; private init; }

    public static FinancialAccount Create(Guid workspaceId, AccountDetails details, Guid createdByUserId, DateTimeOffset now)
    {
        var account = new FinancialAccount
        {
            WorkspaceId = workspaceId,
            IsActive = true,
            CreatedAt = now,
            CreatedByUserId = createdByUserId,
        };
        account.Apply(details);
        return account;
    }

    /// <summary>Conta bancária (corrente ou poupança); dinheiro em espécie não é conta bancária.</summary>
    public static bool IsBankType(AccountType type) => type is AccountType.Checking or AccountType.Savings;

    /// <summary>Elegível a principal ou a pagadora padrão de cartão: bancária e ativa.</summary>
    public bool IsEligiblePayer => IsActive && IsBankType(Type);

    /// <summary>Atualiza os campos cadastrais e a situação. Família, criador e moeda não mudam.</summary>
    public void Update(AccountDetails details, bool isActive)
    {
        if (IsPrimary && (!isActive || !IsBankType(details.Type)))
        {
            throw new InvalidOperationException("A conta principal precisa continuar ativa e bancária; remova a condição de principal antes.");
        }

        Apply(details);
        IsActive = isActive;
    }

    /// <summary>Marca como principal. A anterior precisa ter sido desmarcada antes (índice único parcial no banco).</summary>
    public void MarkPrimary()
    {
        if (!IsEligiblePayer)
        {
            throw new InvalidOperationException("Somente conta bancária ativa pode ser a conta principal.");
        }

        IsPrimary = true;
    }

    public void ClearPrimary() => IsPrimary = false;

    private void Apply(AccountDetails details)
    {
        Name = details.Name;
        Institution = details.Institution;
        Type = details.Type;
        Scope = details.Scope;
        ResponsibleUserId = details.ResponsibleUserId;
        OpeningBalance = details.OpeningBalance?.Amount;
        OpeningBalanceDate = details.OpeningBalance?.Date;
        OverdraftLimit = details.OverdraftLimit;
        OverdraftMonthlyRate = details.OverdraftMonthlyRate;
        OverdraftInterestDay = details.OverdraftInterestDay;
    }
}

/// <summary>Campos cadastrais já validados (ver <see cref="AccountDetails.TryCreate"/>).</summary>
public sealed record AccountDetails
{
    public const decimal MaxOverdraftMonthlyRate = 100m;
    public const int MaxOverdraftRateScale = 4;
    public const int MaxOverdraftInterestDay = 28;

    private AccountDetails(
        string name, string? institution, AccountType type, FinancialScope scope, Guid? responsibleUserId,
        OpeningBalance? openingBalance, decimal? overdraftLimit, decimal? overdraftMonthlyRate, int? overdraftInterestDay)
    {
        Name = name;
        Institution = institution;
        Type = type;
        Scope = scope;
        ResponsibleUserId = responsibleUserId;
        OpeningBalance = openingBalance;
        OverdraftLimit = overdraftLimit;
        OverdraftMonthlyRate = overdraftMonthlyRate;
        OverdraftInterestDay = overdraftInterestDay;
    }

    public string Name { get; }

    public string? Institution { get; }

    public AccountType Type { get; }

    public FinancialScope Scope { get; }

    public Guid? ResponsibleUserId { get; }

    /// <summary>Saldo inicial com data de referência; null = não informado.</summary>
    public OpeningBalance? OpeningBalance { get; }

    public decimal? OverdraftLimit { get; }

    public decimal? OverdraftMonthlyRate { get; }

    public int? OverdraftInterestDay { get; }

    /// <summary>
    /// Valida nome (obrigatório, até 100), instituição (opcional, até 100), os valores textuais de tipo e
    /// escopo, que precisam ser exatamente um dos nomes permitidos, e o saldo inicial (valor e data juntos ou
    /// ambos ausentes). Espaços nas pontas são removidos.
    /// </summary>
    public static AccountDetails? TryCreate(
        string? name, string? institution, string? type, string? scope, Guid? responsibleUserId,
        decimal? openingBalance, DateOnly? openingBalanceDate,
        out Dictionary<string, string[]> errors) =>
        TryCreate(name, institution, type, scope, responsibleUserId, openingBalance, openingBalanceDate, null, out errors);

    public static AccountDetails? TryCreate(
        string? name, string? institution, string? type, string? scope, Guid? responsibleUserId,
        decimal? openingBalance, DateOnly? openingBalanceDate, decimal? overdraftLimit,
        out Dictionary<string, string[]> errors, decimal? overdraftMonthlyRate = null, int? overdraftInterestDay = null)
    {
        errors = [];
        var trimmedName = name?.Trim() ?? string.Empty;
        var trimmedInstitution = string.IsNullOrWhiteSpace(institution) ? null : institution.Trim();

        if (trimmedName.Length == 0)
        {
            errors["name"] = ["Informe o nome da conta."];
        }
        else if (trimmedName.Length > FinancialAccount.NameMaxLength)
        {
            errors["name"] = [$"O nome deve ter no máximo {FinancialAccount.NameMaxLength} caracteres."];
        }

        if (trimmedInstitution is { Length: > FinancialAccount.InstitutionMaxLength })
        {
            errors["institution"] = [$"A instituição deve ter no máximo {FinancialAccount.InstitutionMaxLength} caracteres."];
        }

        if (!AccountTypes.TryParse(type, out var parsedType))
        {
            errors["type"] = ["Tipo inválido. Use Checking, Savings ou Cash."];
        }

        if (!FinancialScopes.TryParse(scope, out var parsedScope))
        {
            errors["financialScope"] = ["Escopo inválido. Use PF ou PJ."];
        }

        if (responsibleUserId == Guid.Empty)
        {
            errors["responsibleUserId"] = ["Responsável inválido."];
        }

        var parsedBalance = Accounts.OpeningBalance.TryCreate(openingBalance, openingBalanceDate, errors);

        if (overdraftLimit is { } limit)
        {
            if (!FinancialAccount.IsBankType(parsedType)) errors["overdraftLimit"] = ["Limite de cheque especial só pode ser informado para conta bancária."];
            else if (limit < 0m) errors["overdraftLimit"] = ["O limite de cheque especial não pode ser negativo."];
            else if (Money.Validate(limit, "O limite de cheque especial") is { } limitError) errors["overdraftLimit"] = [limitError];
        }

        ValidateOverdraftCharges(parsedType, overdraftMonthlyRate, overdraftInterestDay, errors);

        return errors.Count == 0
            ? new AccountDetails(trimmedName, trimmedInstitution, parsedType, parsedScope, responsibleUserId, parsedBalance, overdraftLimit, overdraftMonthlyRate, overdraftInterestDay)
            : null;
    }

    /// <summary>Taxa e dia do débito existem juntos: sem um deles não há como estimar quando e quanto o banco cobra.</summary>
    private static void ValidateOverdraftCharges(AccountType type, decimal? rate, int? day, Dictionary<string, string[]> errors)
    {
        if (rate is null && day is null) return;
        if (rate is not { } value) errors["overdraftMonthlyRate"] = ["Informe a taxa do cheque especial ou remova o dia do débito."];
        else if (!FinancialAccount.IsBankType(type)) errors["overdraftMonthlyRate"] = ["Taxa de cheque especial só pode ser informada para conta bancária."];
        else if (value <= 0m || value > MaxOverdraftMonthlyRate) errors["overdraftMonthlyRate"] = ["A taxa do cheque especial deve ser maior que zero e de no máximo 100% ao mês."];
        else if (value.Scale > MaxOverdraftRateScale) errors["overdraftMonthlyRate"] = ["A taxa do cheque especial deve ter no máximo 4 casas decimais."];
        if (day is not { } due) errors["overdraftInterestDay"] = ["Informe o dia do débito dos juros."];
        else if (due is < 1 or > MaxOverdraftInterestDay) errors["overdraftInterestDay"] = ["O dia do débito dos juros deve estar entre 1 e 28."];
    }
}

/// <summary>
/// Saldo da conta no início de <see cref="Date"/>, antes das movimentações desse dia. Pode ser negativo
/// (limite já utilizado); não representa limite de crédito disponível. Centavos exatos, sem arredondamento.
/// </summary>
public sealed record OpeningBalance
{
    private OpeningBalance(decimal amount, DateOnly date)
    {
        Amount = amount;
        Date = date;
    }

    public decimal Amount { get; }

    public DateOnly Date { get; }

    /// <summary>
    /// Ambos ausentes → null sem erro. Só um informado, mais de duas casas decimais (inclusive zeros à direita,
    /// como 1.500, que não são arredondados) ou valor fora do limite → erro em <paramref name="errors"/> e null.
    /// </summary>
    internal static OpeningBalance? TryCreate(decimal? amount, DateOnly? date, Dictionary<string, string[]> errors)
    {
        switch (amount, date)
        {
            case (null, null):
                return null;
            case (null, _):
                errors["openingBalance"] = ["Informe o valor do saldo inicial ou remova a data de referência."];
                return null;
            case (_, null):
                errors["openingBalanceDate"] = ["Informe a data de referência do saldo inicial."];
                return null;
        }

        if (Money.Validate(amount.Value, "O saldo inicial") is { } error)
        {
            errors["openingBalance"] = [error];
            return null;
        }

        return new OpeningBalance(amount.Value, date.Value);
    }
}
