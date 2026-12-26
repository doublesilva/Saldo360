namespace Saldo360.Application.Integrations;

/// <summary>Configuração do servidor para as credenciais de terceiros. Sem chave-mestra ou sem administrador, nada pode ser cadastrado.</summary>
public sealed class IntegrationOptions
{
    public const string SectionName = "Integrations";
    /// <summary>Arquivo com 32 bytes em base64, fora do banco: uma cópia do banco sozinha não abre as credenciais.</summary>
    public string MasterKeyFile { get; set; } = "";
    /// <summary>Ids internos dos usuários administradores, separados por vírgula.</summary>
    public string Administrators { get; set; } = "";

    public bool IsAdministrator(Guid userId) => userId != Guid.Empty
        && Administrators.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(entry => Guid.TryParse(entry, out var id) && id == userId);
}

/// <summary>Um campo que o administrador preenche. Todos são obrigatórios.</summary>
public sealed record IntegrationField(string Key, string Label, string Help, bool Secret);

public sealed record IntegrationDescriptor(string Key, string Name, string Description, IReadOnlyList<IntegrationField> Fields);

public enum IntegrationCheckStatus { Valid, Refused, Unreachable }

/// <summary>Resultado de conferir a credencial no terceiro. <c>Message</c> nunca repete o que foi digitado.</summary>
public sealed record IntegrationCheck(IntegrationCheckStatus Status, string? AccountId = null, string? AccountLabel = null, string? Field = null, string? Message = null);

/// <summary>
/// Contrato de uma integração. Para acrescentar outra, implemente esta interface e registre-a: a API e o armazenamento cifrado já servem. O código é sempre do próprio
/// aplicativo; nada é carregado de fora em execução.
/// </summary>
public interface IIntegrationProvider
{
    IntegrationDescriptor Descriptor { get; }

    /// <summary>Confere formato e validade no terceiro, sem nenhum efeito além da consulta. Não lança por falha do terceiro.</summary>
    Task<IntegrationCheck> CheckAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct);

    /// <summary>A nova credencial é de outra conta: o que dependia da anterior deixa de valer.</summary>
    Task AccountChangedAsync(CancellationToken ct);
}

/// <summary>Credencial aberta, só em memória. É uma classe, e não um record, para o segredo não aparecer em ToString.</summary>
public sealed class IntegrationAccount(string accountId, string accountLabel, IReadOnlyDictionary<string, string> values)
{
    public string AccountId { get; } = accountId;
    public string AccountLabel { get; } = accountLabel;
    public IReadOnlyDictionary<string, string> Values { get; } = values;
}

public interface IIntegrationCredentials
{
    /// <summary>Nulo quando não há credencial ou ela não pode ser aberta com a chave-mestra atual.</summary>
    Task<IntegrationAccount?> GetAsync(string provider, CancellationToken ct);
}

public enum IntegrationState { NotConfigured, Configured, Unreadable }

public sealed record IntegrationDto(string Key, string Name, string Description, IReadOnlyList<IntegrationField> Fields, IntegrationState State, string? AccountLabel, DateTimeOffset? UpdatedAt);

/// <summary><c>VaultReady</c> falso = falta a chave-mestra no servidor.</summary>
public sealed record IntegrationListDto(bool VaultReady, IReadOnlyList<IntegrationDto> Items);

public enum IntegrationOutcome { Ok, NotFound, VaultNotReady, Invalid, Refused, Unreachable, NotConfigured, Conflict }
public sealed record IntegrationResult<T>(IntegrationOutcome Outcome, T? Value = default, string? Field = null, string? Message = null);

/// <summary>Administração das credenciais. Quem não é administrador recebe <c>NotFound</c>, como se o recurso não existisse.</summary>
public interface IIntegrationService
{
    Task<IntegrationResult<IntegrationListDto>> ListAsync(Guid userId, CancellationToken ct);
    Task<IntegrationResult<IntegrationDto>> SaveAsync(Guid userId, string provider, IReadOnlyDictionary<string, string>? values, CancellationToken ct);
    Task<IntegrationResult<IntegrationDto>> TestAsync(Guid userId, string provider, CancellationToken ct);
    Task<IntegrationResult<IntegrationDto>> RemoveAsync(Guid userId, string provider, CancellationToken ct);
}
