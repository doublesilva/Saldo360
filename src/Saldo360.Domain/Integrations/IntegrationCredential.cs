namespace Saldo360.Domain.Integrations;

/// <summary>
/// Credencial de uma integração de terceiros, uma por instalação: não pertence a um orçamento e não é apagada com os dados financeiros. Os valores chegam aqui já cifrados.
/// Remover apaga o segredo e mantém a conta externa, para perceber quando a próxima credencial é de outra conta.
/// </summary>
public sealed class IntegrationCredential
{
    public const int ProviderMaxLength = 40;
    public const int KeyIdMaxLength = 16;
    public const int AccountMaxLength = 100;

    private IntegrationCredential() { Provider = string.Empty; }

    public string Provider { get; private init; }
    public string? ProtectedValues { get; private set; }
    /// <summary>Identifica a chave-mestra usada, sem revelá-la.</summary>
    public string? KeyId { get; private set; }
    /// <summary>Identificador público da conta no terceiro (por exemplo, o número do bot).</summary>
    public string? AccountId { get; private set; }
    /// <summary>Nome público da conta no terceiro (por exemplo, o usuário do bot).</summary>
    public string? AccountLabel { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public Guid UpdatedByUserId { get; private set; }
    public uint Version { get; private set; }

    public static IntegrationCredential Create(string provider) => new() { Provider = provider };

    public void Store(string protectedValues, string keyId, string accountId, string accountLabel, Guid userId, DateTimeOffset now)
    {
        (ProtectedValues, KeyId, AccountId, AccountLabel) = (protectedValues, keyId, accountId, accountLabel);
        (UpdatedByUserId, UpdatedAt) = (userId, now);
    }

    /// <summary>O nome público mudou no terceiro; a credencial é a mesma.</summary>
    public void Rename(string accountLabel) => AccountLabel = accountLabel;

    public void Remove(Guid userId, DateTimeOffset now) => (ProtectedValues, KeyId, UpdatedByUserId, UpdatedAt) = (null, null, userId, now);
}
