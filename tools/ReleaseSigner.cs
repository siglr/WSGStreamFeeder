using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;

// Maintainer tool only. No private key or signer ships in the app.
internal static class ReleaseSigner
{
    private const string Product = "WSG-Stream-Feeder";
    private const int MaxDpapiSize = 16_384;
    private const int MaxManifestSize = 256_000;
    private const string Usage = "Usage: ReleaseSigner verify KEY.dpapi | sign KEY.dpapi MANIFEST.json | export KEY.dpapi BACKUP.wsgsf-key | import KEY.dpapi BACKUP.wsgsf-key";

    private static int Main(string[] args)
    {
        try { Run(args, ReleasePublicKey.Xml, PromptForPassphrase); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    internal static void Run(string[] args, string expectedPublicKey, Func<bool, byte[]> getPassphrase)
    {
        if (args.Length < 2) throw new ArgumentException(Usage);
        var keyPath = PrivatePath(args[1], ".dpapi");
        switch (args[0])
        {
            case "verify" when args.Length == 2:
                using (LoadTrusted(keyPath, expectedPublicKey)) { }
                Console.WriteLine("Local signing key matches the published Stream Feeder public key.");
                break;
            case "sign" when args.Length == 3:
                using (var rsa = LoadTrusted(keyPath, expectedPublicKey))
                    SignManifest(rsa, expectedPublicKey, args[2]);
                break;
            case "export" when args.Length == 3:
                var exportPath = PrivatePath(args[2], ".wsgsf-key");
                RequireAbsent(exportPath);
                using (var rsa = LoadTrusted(keyPath, expectedPublicKey))
                {
                    var passphrase = getPassphrase(true);
                    try
                    {
                        var raw = rsa.ExportCspBlob(true);
                        try { WriteNew(exportPath, PortableReleaseKey.Encrypt(raw, passphrase), ownerOnly: false, makeParent: false); }
                        finally { CryptographicOperations.ZeroMemory(raw); }
                    }
                    finally { CryptographicOperations.ZeroMemory(passphrase); }
                }
                Console.WriteLine("Encrypted transfer backup saved. The original signing key was not changed.");
                break;
            case "import" when args.Length == 3:
                var importPath = PrivatePath(args[2], ".wsgsf-key");
                RequireAbsent(keyPath);
                var encrypted = ReadBounded(importPath, PortableReleaseKey.MaxSize);
                var password = getPassphrase(false);
                try
                {
                    var raw = PortableReleaseKey.Decrypt(encrypted, password);
                    try
                    {
                        using var rsa = OpenTrusted(raw, expectedPublicKey);
                        WriteNew(keyPath, ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser),
                            ownerOnly: true, makeParent: true);
                    }
                    finally { CryptographicOperations.ZeroMemory(raw); }
                }
                finally { CryptographicOperations.ZeroMemory(password); }
                using (LoadTrusted(keyPath, expectedPublicKey)) { }
                Console.WriteLine("Matching release key enrolled for this Windows user on this computer.");
                break;
            default:
                throw new ArgumentException(Usage);
        }
    }

    private static RSACryptoServiceProvider LoadTrusted(string path, string expected)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Local signing key not found. Import an encrypted backup from a working signing computer.");
        byte[] raw;
        try { raw = ProtectedData.Unprotect(ReadBounded(path, MaxDpapiSize), null, DataProtectionScope.CurrentUser); }
        catch (CryptographicException e)
        {
            throw new CryptographicException("This Windows user could not unlock the local key. Export an encrypted backup on the working signing computer; do not copy the DPAPI file.", e);
        }
        try { return OpenTrusted(raw, expected); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    private static RSACryptoServiceProvider OpenTrusted(byte[] raw, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) throw new InvalidOperationException("The published Stream Feeder verification key is missing.");
        var rsa = new RSACryptoServiceProvider(new CspParameters { Flags = CspProviderFlags.CreateEphemeralKey })
        {
            PersistKeyInCsp = false
        };
        try
        {
            rsa.ImportCspBlob(raw);
            using var trusted = RSA.Create();
            trusted.FromXmlString(expected);
            var actual = rsa.ExportParameters(false);
            var known = trusted.ExportParameters(false);
            if (rsa.PublicOnly ||
                !CryptographicOperations.FixedTimeEquals(actual.Modulus, known.Modulus) ||
                !CryptographicOperations.FixedTimeEquals(actual.Exponent, known.Exponent))
                throw new CryptographicException("This key does not match the published Stream Feeder verification key.");
            return rsa;
        }
        catch { rsa.Dispose(); throw; }
    }

    private static void SignManifest(RSACryptoServiceProvider rsa, string expectedPublicKey, string manifest)
    {
        var path = Path.GetFullPath(manifest);
        using var reader = new StreamReader(new MemoryStream(ReadBounded(path, MaxManifestSize)), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        var json = JsonNode.Parse(reader.ReadToEnd())?.AsObject()
            ?? throw new InvalidDataException("Missing release manifest.");
        var product = (string?)json["product"];
        var version = (string?)json["version"];
        if (product != Product || (int?)json["schema"] != 1 || !Version.TryParse(version, out var parsed) ||
            parsed.Build < 0 || parsed.Revision >= 0 || parsed.ToString() != version)
            throw new InvalidDataException("Wrong release identity.");

        byte[] message;
        if (json["files"] is JsonObject items)
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in items)
            {
                var hash = (string?)entry.Value;
                if (Path.GetFileName(entry.Key) != entry.Key || !IsDigest(hash))
                    throw new InvalidDataException("Invalid managed package file.");
                files.Add(entry.Key, hash!);
            }
            message = ReleaseTrust.InventoryMessage(Product, version!, files);
        }
        else
        {
            var hash = (string?)json["sha256"];
            var size = (long?)json["size"] ?? 0;
            if (size <= 0 || !IsDigest(hash)) throw new InvalidDataException("Invalid release package hash or size.");
            message = ReleaseTrust.ReleaseMessage(Product, version!, hash!, size);
        }
        // The updater hashes the exact published XML, not a serialization from a new provider.
        json["keyId"] = ReleaseTrust.Digest(Encoding.UTF8.GetBytes(expectedPublicKey));
        json["signature"] = Convert.ToBase64String(rsa.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var temp = TemporarySibling(path);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(Encoding.UTF8.GetBytes(json.ToJsonString() + "\n"));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static bool IsDigest(string? hash)
    {
        if (hash?.Length != 64) return false;
        foreach (var c in hash)
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }

    private static string PrivatePath(string input, string extension)
    {
        if (!Path.IsPathFullyQualified(input)) throw new IOException("Choose an absolute path on a local drive.");
        var path = Path.GetFullPath(input);
        var root = Path.GetPathRoot(path)!;
        if (root.Length != 3 || root[1] != ':' ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase) ||
            path.AsSpan(root.Length).Contains(':'))
            throw new IOException("Choose a local or removable drive and use the required private file extension " + extension + ".");
        if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Linked key and backup files are not allowed.");

        for (var folder = Directory.GetParent(path); folder != null; folder = folder.Parent)
        {
            if (!folder.Exists) continue;
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Use a private location outside linked or redirected folders.");
            var dotGit = Path.Combine(folder.FullName, ".git");
            if (Directory.Exists(dotGit) || File.Exists(dotGit))
                throw new IOException("Keep signing keys and transfer backups outside Git repositories.");
        }
        return path;
    }

    private static void RequireAbsent(string path)
    {
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Destination already exists; it was not overwritten.");
    }

    private static byte[] ReadBounded(string path, int limit)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > limit) throw new InvalidDataException("Invalid input file size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static string TemporarySibling(string path) => path + "." + Guid.NewGuid().ToString("N") + ".tmp";

    private static void WriteNew(string path, byte[] bytes, bool ownerOnly, bool makeParent)
    {
        if (makeParent)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Recheck after creating a new local parent; never change an existing folder's ACL.
            PrivatePath(path, ".dpapi");
        }
        RequireAbsent(path);
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            throw new DirectoryNotFoundException("Choose an existing private transfer folder.");
        var temp = TemporarySibling(path);
        try
        {
            using var user = ownerOnly ? WindowsIdentity.GetCurrent() : null;
            var acl = ownerOnly ? new FileSecurity() : null;
            if (acl != null)
            {
                acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                acl.AddAccessRule(new FileSystemAccessRule(user!.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            }
            using (var stream = acl == null
                ? new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                : new FileInfo(temp).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, acl))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: false);
        }
        finally { File.Delete(temp); }
    }

    private static byte[] PromptForPassphrase(bool confirm)
    {
        if (Console.IsInputRedirected) throw new InvalidOperationException("Run enrollment in an interactive Windows terminal. Never pass the passphrase as an argument or through a pipe.");
        if (confirm)
            Console.Error.WriteLine("Use a strong unique passphrase, such as six independently generated random words.");
        using var first = ReadHidden(confirm ? "New backup passphrase: " : "Backup passphrase: ");
        if (confirm && first.Length < 20) throw new ArgumentException("Choose a passphrase of at least 20 characters.");
        var password = Encode(first);
        try
        {
            if (confirm)
            {
                using var second = ReadHidden("Confirm passphrase: ");
                var repeated = Encode(second);
                try
                {
                    if (!CryptographicOperations.FixedTimeEquals(password, repeated))
                        throw new ArgumentException("Passphrases did not match; no backup was written.");
                }
                finally { CryptographicOperations.ZeroMemory(repeated); }
            }
            return password;
        }
        catch { CryptographicOperations.ZeroMemory(password); throw; }
    }

    private static SecureString ReadHidden(string prompt)
    {
        Console.Error.Write(prompt);
        var value = new SecureString();
        try
        {
            for (;;)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Escape) throw new OperationCanceledException("Signing-key transfer canceled.");
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (value.Length > 0) value.RemoveAt(value.Length - 1);
                }
                else if (!char.IsControl(key.KeyChar) && value.Length < 256) value.AppendChar(key.KeyChar);
            }
            if (value.Length == 0) throw new ArgumentException("Passphrase cannot be empty.");
            value.MakeReadOnly();
            return value;
        }
        catch { value.Dispose(); throw; }
        finally { Console.Error.WriteLine(); }
    }

    private static byte[] Encode(SecureString value)
    {
        var pointer = Marshal.SecureStringToGlobalAllocUnicode(value);
        var chars = new char[value.Length];
        try
        {
            Marshal.Copy(pointer, chars, 0, chars.Length);
            return new UTF8Encoding(false, true).GetBytes(chars);
        }
        finally
        {
            Array.Clear(chars);
            Marshal.ZeroFreeGlobalAllocUnicode(pointer);
        }
    }
}
