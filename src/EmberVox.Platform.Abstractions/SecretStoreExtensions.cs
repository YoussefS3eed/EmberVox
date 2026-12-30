using System.Security.Cryptography;
using System.Text;

namespace EmberVox.Platform.Abstractions;

public static class SecretStoreExtensions
{
    public static async Task SetStringAsync(this ISecretStore store, string key, string value, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(value))
        {
            await store.DeleteSecretAsync(key, ct).ConfigureAwait(false);
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(value);
        try
        {
            await store.SetSecretAsync(key, bytes, ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static async Task<string?> GetStringAsync(this ISecretStore store, string key, CancellationToken ct = default)
    {
        var bytes = await store.GetSecretAsync(key, ct).ConfigureAwait(false);
        if (bytes is null) return null;
        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
