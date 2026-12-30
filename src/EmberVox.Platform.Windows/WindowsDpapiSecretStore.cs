using System.Security.Cryptography;
using System.Text;
using EmberVox.Platform.Abstractions;

namespace EmberVox.Platform.Windows;

/// <summary>
/// Windows DPAPI-backed secret store using DataProtectionScope.CurrentUser.
/// Stores encrypted blobs in %LOCALAPPDATA%\EmberVox\vault\&lt;safe-key&gt;.dpapi.
/// </summary>
public sealed class WindowsDpapiSecretStore : ISecretStore
{
    private readonly string _vaultDir;

    public WindowsDpapiSecretStore(string? vaultDirectory = null)
    {
        _vaultDir = vaultDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EmberVox",
            "vault");
    }

    public Task SetSecretAsync(string key, ReadOnlyMemory<byte> plaintext, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_vaultDir);
        var path = GetSecretPath(key);
        var protectedBytes = ProtectedData.Protect(plaintext.ToArray(), BuildEntropy(key), DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path, protectedBytes);
        return Task.CompletedTask;
    }

    public Task<byte[]?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        var path = GetSecretPath(key);
        if (!File.Exists(path))
            return Task.FromResult<byte[]?>(null);

        try
        {
            var protectedBytes = File.ReadAllBytes(path);
            var plaintext = ProtectedData.Unprotect(protectedBytes, BuildEntropy(key), DataProtectionScope.CurrentUser);
            return Task.FromResult<byte[]?>(plaintext);
        }
        catch
        {
            return Task.FromResult<byte[]?>(null);
        }
    }

    public Task DeleteSecretAsync(string key, CancellationToken ct = default)
    {
        var path = GetSecretPath(key);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    public async Task SetStringAsync(string key, string value, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(value))
        {
            await DeleteSecretAsync(key, ct).ConfigureAwait(false);
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(value);
        try
        {
            await SetSecretAsync(key, bytes, ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public async Task<string?> GetStringAsync(string key, CancellationToken ct = default)
    {
        var bytes = await GetSecretAsync(key, ct).ConfigureAwait(false);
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

    private string GetSecretPath(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return Path.Combine(_vaultDir, $"{hash[..24]}.dpapi");
    }

    private static byte[] BuildEntropy(string key) => Encoding.UTF8.GetBytes($"embervox:dpapi:v1:{key}");
}
