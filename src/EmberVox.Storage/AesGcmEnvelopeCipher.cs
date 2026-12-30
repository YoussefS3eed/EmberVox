using System.Security.Cryptography;
using System.Text;

namespace EmberVox.Storage;

/// <summary>
/// Per-row AES-256-GCM authenticated envelope encryption.
/// Binary format: [1B version=0x01][12B random nonce][16B auth tag][NB ciphertext].
/// AAD is bound to "embervox:v1:{tableName}:{rowId}" to prevent cross-row ciphertext swapping.
/// </summary>
public sealed class AesGcmEnvelopeCipher : IDisposable
{
    public const byte CurrentVersion = 0x01;
    public const int KeySizeBytes = 32;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;

    private readonly byte[] _masterKey;
    private bool _disposed;

    public AesGcmEnvelopeCipher(ReadOnlySpan<byte> masterKey)
    {
        if (masterKey.Length != KeySizeBytes)
            throw new ArgumentException($"AES-256-GCM requires a {KeySizeBytes}-byte master key.", nameof(masterKey));

        _masterKey = masterKey.ToArray();
    }

    public static byte[] GenerateMasterKey() => RandomNumberGenerator.GetBytes(KeySizeBytes);

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, string tableName, string rowId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var output = new byte[1 + NonceSizeBytes + TagSizeBytes + plaintext.Length];
        output[0] = CurrentVersion;

        var nonce = output.AsSpan(1, NonceSizeBytes);
        RandomNumberGenerator.Fill(nonce);

        var tag = output.AsSpan(1 + NonceSizeBytes, TagSizeBytes);
        var ciphertext = output.AsSpan(1 + NonceSizeBytes + TagSizeBytes, plaintext.Length);
        var aad = BuildAad(tableName, rowId);

        using var aes = new AesGcm(_masterKey, TagSizeBytes);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        return output;
    }

    public byte[] EncryptString(string plaintext, string tableName, string rowId)
    {
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            return Encrypt(bytes, tableName, rowId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public byte[] Decrypt(ReadOnlySpan<byte> blob, string tableName, string rowId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        const int headerSize = 1 + NonceSizeBytes + TagSizeBytes;
        if (blob.Length < headerSize)
            throw new CryptographicException("Encrypted payload is truncated.");

        if (blob[0] != CurrentVersion)
            throw new CryptographicException($"Unsupported envelope version: 0x{blob[0]:X2}.");

        var nonce = blob.Slice(1, NonceSizeBytes);
        var tag = blob.Slice(1 + NonceSizeBytes, TagSizeBytes);
        var ciphertext = blob.Slice(headerSize);
        var plaintext = new byte[ciphertext.Length];
        var aad = BuildAad(tableName, rowId);

        using var aes = new AesGcm(_masterKey, TagSizeBytes);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return plaintext;
    }

    public string DecryptString(ReadOnlySpan<byte> blob, string tableName, string rowId)
    {
        var bytes = Decrypt(blob, tableName, rowId);
        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static byte[] BuildAad(string tableName, string rowId) =>
        Encoding.UTF8.GetBytes($"embervox:v1:{tableName}:{rowId}");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CryptographicOperations.ZeroMemory(_masterKey);
    }
}
