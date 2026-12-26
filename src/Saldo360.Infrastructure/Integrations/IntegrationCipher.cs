using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Saldo360.Application.Integrations;

namespace Saldo360.Infrastructure.Integrations;

/// <summary>
/// Cifra as credenciais com AES-256-GCM. A chave-mestra vem de um arquivo do servidor: as chaves do Data Protection ficam no mesmo banco e não protegeriam uma cópia dele.
/// O provedor e a chave fazem parte da autenticação: um valor copiado para outra integração não abre.
/// </summary>
internal sealed class IntegrationCipher(IntegrationOptions options)
{
    private const string Prefix = "v1.";
    private const int KeyBytes = 32, NonceBytes = 12, TagBytes = 16;

    /// <summary>O arquivo é lido a cada uso: criar ou trocar a chave não exige reiniciar.</summary>
    public string? CurrentKeyId => ReadKey() is { } key ? KeyId(key) : null;

    /// <summary>Nulo quando a chave-mestra não está disponível.</summary>
    public (string Text, string KeyId)? Protect(string provider, IReadOnlyDictionary<string, string> values)
    {
        if (ReadKey() is not { } key) return null;
        var keyId = KeyId(key);
        var plain = JsonSerializer.SerializeToUtf8Bytes(values);
        var output = new byte[NonceBytes + TagBytes + plain.Length];
        var nonce = output.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(nonce, plain, output.AsSpan(NonceBytes + TagBytes), output.AsSpan(NonceBytes, TagBytes), Context(provider, keyId));
        CryptographicOperations.ZeroMemory(plain);
        return (Prefix + Convert.ToBase64String(output), keyId);
    }

    /// <summary>Nulo quando a chave é outra, falta ou o valor foi alterado.</summary>
    public IReadOnlyDictionary<string, string>? Unprotect(string provider, string? text, string? keyId)
    {
        if (text is null || keyId is null || !text.StartsWith(Prefix, StringComparison.Ordinal) || ReadKey() is not { } key || KeyId(key) != keyId) return null;
        try
        {
            var input = Convert.FromBase64String(text[Prefix.Length..]);
            if (input.Length < NonceBytes + TagBytes) return null;
            var plain = new byte[input.Length - NonceBytes - TagBytes];
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(input.AsSpan(0, NonceBytes), input.AsSpan(NonceBytes + TagBytes), input.AsSpan(NonceBytes, TagBytes), plain, Context(provider, keyId));
            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(plain);
            CryptographicOperations.ZeroMemory(plain);
            return values;
        }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException) { return null; }
    }

    private byte[]? ReadKey()
    {
        if (string.IsNullOrWhiteSpace(options.MasterKeyFile)) return null;
        try
        {
            var key = Convert.FromBase64String(File.ReadAllText(options.MasterKeyFile).Trim());
            return key.Length == KeyBytes ? key : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException) { return null; }
    }

    private static byte[] Context(string provider, string keyId) => Encoding.UTF8.GetBytes($"saldo360.integration.v1|{provider}|{keyId}");
    private static string KeyId(byte[] key) => Convert.ToHexStringLower(HMACSHA256.HashData(key, "saldo360.integration.key-id"u8))[..16];
}
