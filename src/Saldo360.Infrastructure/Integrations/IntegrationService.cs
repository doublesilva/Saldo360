using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Saldo360.Application.Integrations;
using Saldo360.Domain.Integrations;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Integrations;

/// <summary>Lê a credencial no banco a cada uso: salvar, trocar ou remover vale sem reiniciar e em qualquer instância.</summary>
internal sealed class IntegrationCredentials(IServiceScopeFactory scopes, IntegrationCipher cipher) : IIntegrationCredentials
{
    public async Task<IntegrationAccount?> GetAsync(string provider, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<Saldo360DbContext>().IntegrationCredentials.AsNoTracking().SingleOrDefaultAsync(c => c.Provider == provider, ct);
        return stored is { AccountId: { } id, AccountLabel: { } label } && cipher.Unprotect(provider, stored.ProtectedValues, stored.KeyId) is { } values ? new(id, label, values) : null;
    }
}

internal sealed class IntegrationService(
    Saldo360DbContext db, IEnumerable<IIntegrationProvider> providers, IntegrationCipher cipher, IntegrationOptions options, TimeProvider clock, ILogger<IntegrationService> logger) : IIntegrationService
{
    public const int ValueMaxLength = 500;

    public async Task<IntegrationResult<IntegrationListDto>> ListAsync(Guid userId, CancellationToken ct)
    {
        if (!options.IsAdministrator(userId)) return new(IntegrationOutcome.NotFound);
        var stored = await db.IntegrationCredentials.AsNoTracking().ToDictionaryAsync(c => c.Provider, ct);
        return new(IntegrationOutcome.Ok, new(cipher.CurrentKeyId is not null, [.. providers.Select(p => Describe(p.Descriptor, stored.GetValueOrDefault(p.Descriptor.Key)))]));
    }

    public async Task<IntegrationResult<IntegrationDto>> SaveAsync(Guid userId, string provider, IReadOnlyDictionary<string, string>? values, CancellationToken ct)
    {
        if (Find(userId, provider) is not { } integration) return new(IntegrationOutcome.NotFound);
        if (cipher.CurrentKeyId is null) return new(IntegrationOutcome.VaultNotReady);
        var clean = new Dictionary<string, string>();
        foreach (var field in integration.Descriptor.Fields)
        {
            var value = values?.GetValueOrDefault(field.Key)?.Trim();
            if (string.IsNullOrEmpty(value)) return new(IntegrationOutcome.Invalid, Field: field.Key, Message: $"Informe: {field.Label}.");
            if (value.Length > ValueMaxLength) return new(IntegrationOutcome.Invalid, Field: field.Key, Message: "O valor informado é longo demais.");
            clean[field.Key] = value;
        }

        // Só entra o que o terceiro reconheceu agora: uma credencial errada nunca substitui a que funciona.
        var check = await integration.CheckAsync(clean, ct);
        if (check.Status == IntegrationCheckStatus.Refused) return new(IntegrationOutcome.Invalid, Field: check.Field, Message: check.Message);
        if (check is not { Status: IntegrationCheckStatus.Valid, AccountId: { } accountId, AccountLabel: { } label }) return new(IntegrationOutcome.Unreachable);
        if (cipher.Protect(provider, clean) is not { } sealedValues) return new(IntegrationOutcome.VaultNotReady);

        var stored = await db.IntegrationCredentials.SingleOrDefaultAsync(c => c.Provider == provider, ct);
        var previous = stored?.AccountId;
        if (stored is null) db.IntegrationCredentials.Add(stored = IntegrationCredential.Create(provider));
        stored.Store(sealedValues.Text, sealedValues.KeyId, accountId, label, userId, clock.GetUtcNow());
        if (!await SaveChangesAsync(ct)) return new(IntegrationOutcome.Conflict);
        logger.LogInformation("Integration credential stored for {Provider} by {UserId}.", provider, userId);

        if (previous is not null && previous != accountId)
        {
            // A credencial já foi trocada: uma falha aqui não a desfaz, e o terceiro ainda recusa o que pertencia à conta anterior.
            try { await integration.AccountChangedAsync(CancellationToken.None); }
            catch (Exception error) { logger.LogWarning("Integration {Provider} could not finish the account change ({ErrorType}).", provider, error.GetType().Name); }
        }
        return new(IntegrationOutcome.Ok, Describe(integration.Descriptor, stored));
    }

    public async Task<IntegrationResult<IntegrationDto>> TestAsync(Guid userId, string provider, CancellationToken ct)
    {
        if (Find(userId, provider) is not { } integration) return new(IntegrationOutcome.NotFound);
        var stored = await db.IntegrationCredentials.SingleOrDefaultAsync(c => c.Provider == provider, ct);
        if (cipher.Unprotect(provider, stored?.ProtectedValues, stored?.KeyId) is not { } values) return new(IntegrationOutcome.NotConfigured);
        var check = await integration.CheckAsync(values, ct);
        if (check.Status == IntegrationCheckStatus.Refused) return new(IntegrationOutcome.Refused, Message: check.Message);
        if (check is not { Status: IntegrationCheckStatus.Valid, AccountLabel: { } label }) return new(IntegrationOutcome.Unreachable);
        if (label != stored!.AccountLabel)
        {
            stored.Rename(label);
            if (!await SaveChangesAsync(ct)) return new(IntegrationOutcome.Conflict);
        }
        return new(IntegrationOutcome.Ok, Describe(integration.Descriptor, stored));
    }

    public async Task<IntegrationResult<IntegrationDto>> RemoveAsync(Guid userId, string provider, CancellationToken ct)
    {
        if (Find(userId, provider) is not { } integration) return new(IntegrationOutcome.NotFound);
        var stored = await db.IntegrationCredentials.SingleOrDefaultAsync(c => c.Provider == provider, ct);
        if (stored?.ProtectedValues is not null)
        {
            stored.Remove(userId, clock.GetUtcNow());
            if (!await SaveChangesAsync(ct)) return new(IntegrationOutcome.Conflict);
            logger.LogInformation("Integration credential removed for {Provider} by {UserId}.", provider, userId);
        }
        return new(IntegrationOutcome.Ok, Describe(integration.Descriptor, stored));
    }

    private IIntegrationProvider? Find(Guid userId, string provider) => options.IsAdministrator(userId) ? providers.SingleOrDefault(p => p.Descriptor.Key == provider) : null;

    private IntegrationDto Describe(IntegrationDescriptor descriptor, IntegrationCredential? stored)
    {
        var state = stored?.ProtectedValues is null ? IntegrationState.NotConfigured
            : cipher.Unprotect(descriptor.Key, stored.ProtectedValues, stored.KeyId) is null ? IntegrationState.Unreadable : IntegrationState.Configured;
        return new(descriptor.Key, descriptor.Name, descriptor.Description, descriptor.Fields, state, state == IntegrationState.NotConfigured ? null : stored!.AccountLabel, stored?.UpdatedAt);
    }

    /// <summary>Falso quando outro administrador gravou ao mesmo tempo.</summary>
    private async Task<bool> SaveChangesAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException) { return false; }
    }
}
