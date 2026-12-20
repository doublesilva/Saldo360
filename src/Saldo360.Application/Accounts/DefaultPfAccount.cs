namespace Saldo360.Application.Accounts;

/// <summary>
/// Escolha única da conta PF do planejamento e do repasse PJ → PF (FINUX-02): a principal; sem principal, a primeira pelo nome. Recebe só contas PF ativas.
/// Duas escolhas diferentes fariam o repasse entrar numa conta e o plano mostrar outra.
/// </summary>
public static class DefaultPfAccount
{
    public sealed record Candidate(Guid Id, string Name, bool IsPrimary);

    public static Guid? Choose(IEnumerable<Candidate> activePfAccounts) =>
        activePfAccounts.OrderByDescending(a => a.IsPrimary).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Id).Select(a => (Guid?)a.Id).FirstOrDefault();
}
