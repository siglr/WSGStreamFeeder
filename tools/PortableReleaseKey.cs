using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

// Offline transfer format only. The shipped app and updater do not read this format.
internal static class PortableReleaseKey
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WSGSF-KEY-BACKUP-V1\0");
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int MinKeyBytes = 256;
    internal const int MaxKeyBytes = 4096;
    private const int Iterations = 600_000;
    private static int HeaderSize => Magic.Length + SaltBytes + NonceBytes;
    internal static int MaxSize => HeaderSize + MaxKeyBytes + TagBytes;

    internal static byte[] Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> password)
    {
        if (key.Length is < MinKeyBytes or > MaxKeyBytes) throw new InvalidDataException("Invalid private-key size.");
        var output = new byte[HeaderSize + key.Length + TagBytes];
        var header = output.AsSpan(0, HeaderSize);
        var salt = header.Slice(Magic.Length, SaltBytes);
        var nonce = header.Slice(Magic.Length + SaltBytes, NonceBytes);
        Magic.CopyTo(header);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        var derived = Derive(password, salt);
        try
        {
            using var aes = new AesGcm(derived, TagBytes);
            aes.Encrypt(nonce, key, output.AsSpan(HeaderSize, key.Length), output.AsSpan(HeaderSize + key.Length), header);
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(derived); }
    }

    internal static byte[] Decrypt(ReadOnlySpan<byte> input, ReadOnlySpan<byte> password)
    {
        if (input.Length < HeaderSize + MinKeyBytes + TagBytes || input.Length > MaxSize || !input.StartsWith(Magic))
            throw new InvalidDataException("Unrecognized or invalid Stream Feeder key backup.");
        var encrypted = input.Slice(HeaderSize, input.Length - HeaderSize - TagBytes);
        var derived = Derive(password, input.Slice(Magic.Length, SaltBytes));
        var plaintext = new byte[encrypted.Length];
        try
        {
            using var aes = new AesGcm(derived, TagBytes);
            aes.Decrypt(input.Slice(Magic.Length + SaltBytes, NonceBytes), encrypted, input[^TagBytes..], plaintext, input[..HeaderSize]);
            return plaintext;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new CryptographicException("Wrong passphrase or damaged key backup; no local key was written.");
        }
        finally { CryptographicOperations.ZeroMemory(derived); }
    }

    private static byte[] Derive(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt)
    {
        if (password.Length is < 1 or > 1024) throw new ArgumentException("Invalid passphrase length.");
        return Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
    }
}
