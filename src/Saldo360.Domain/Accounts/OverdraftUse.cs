namespace Saldo360.Domain.Accounts;

/// <summary>
/// Conta única do cheque especial (FINUX-02): quanto do limite um saldo usa, quanto sobra e quanto passou dele. Toda tela e projeção lê daqui; ninguém refaz a conta.
/// O limite é crédito do banco, nunca dinheiro próprio: ele não entra em saldo nem em receita.
/// </summary>
public static class OverdraftUse
{
    /// <summary>Limite usado por um saldo: o valor negativo, ou zero com saldo positivo.</summary>
    public static decimal Used(decimal balance) => Math.Max(0m, -balance);

    /// <summary>Quanto do limite ainda pode ser usado; nulo quando nenhum limite foi informado.</summary>
    public static decimal? Available(decimal? limit, decimal used) => limit is { } known ? Math.Max(0m, known - used) : null;

    /// <summary>Quanto o uso passou do limite; nulo quando nenhum limite foi informado.</summary>
    public static decimal? Excess(decimal? limit, decimal used) => limit is { } known ? Math.Max(0m, used - known) : null;
}
