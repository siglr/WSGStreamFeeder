using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

internal static class SigningChecks
{
    static int Main()
    {
        int checks = 0;
        void Pass(string label) { checks++; Console.WriteLine("PASS: " + label); }
        void Check(bool success, string label) { if (!success) throw new Exception(label); Pass(label); }
        void Refuse<T>(Action run, string label) where T : Exception
        {
            try { run(); }
            catch (T) { Pass(label); return; }
            throw new Exception("Did not refuse: " + label);
        }

        var fixture = Directory.CreateTempSubdirectory("wsgsf-signing-test-");
        var original = Path.Combine(fixture.FullName, "original.dpapi");
        var enrolled = Path.Combine(fixture.FullName, "second-profile", "enrolled.dpapi");
        var backup = Path.Combine(fixture.FullName, "transfer.wsgsf-key");
        var backup2 = Path.Combine(fixture.FullName, "second-transfer.wsgsf-key");
        var rejected = Path.Combine(fixture.FullName, "rejected.dpapi");
        var manifest = Path.Combine(fixture.FullName, "release.json");
        var inventory = Path.Combine(fixture.FullName, "app-files.json");
        // Random, disposable and never used for release trust.
        var password = RandomNumberGenerator.GetBytes(32);
        byte[] Supply(bool _) => (byte[])password.Clone();
        byte[] NoPrompt(bool _) => throw new Exception("Unexpected passphrase request.");
        string? publicXml = null;
        void Run(string verb, string target, string? other = null, string? expected = null,
            Func<bool, byte[]>? callback = null) =>
            ReleaseSigner.Run(other == null ? [verb, target] : [verb, target, other],
                expected ?? publicXml!, callback ?? Supply);
        try
        {
            using var legacy = new RSACryptoServiceProvider(3072) { PersistKeyInCsp = false };
            var raw = legacy.ExportCspBlob(true);
            publicXml = legacy.ToXmlString(false);
            try { File.WriteAllBytes(original, ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(raw); }
            var originalBytes = File.ReadAllBytes(original);

            Run("verify", original, callback: NoPrompt);
            Pass("legacy DPAPI/CSP key is recognized, no prompt");
            Run("export", original, backup);
            Run("export", original, backup2);
            Check(!File.ReadAllBytes(backup).SequenceEqual(File.ReadAllBytes(backup2)),
                "fresh salt and nonce produce different encrypted files");
            Check(File.ReadAllBytes(original).SequenceEqual(originalBytes), "original DPAPI file remains byte-for-byte unchanged");
            var backupBytes = File.ReadAllBytes(backup);
            Refuse<IOException>(() => Run("export", original, backup, callback: NoPrompt),
                "export refuses to overwrite even before a passphrase prompt");
            Check(File.ReadAllBytes(backup).SequenceEqual(backupBytes), "refused export leaves encrypted backup unchanged");

            Refuse<CryptographicException>(() => Run("import", rejected, backup, callback: _ => RandomNumberGenerator.GetBytes(32)),
                "wrong passphrase cannot enroll a key");
            Check(!File.Exists(rejected), "wrong passphrase writes no key");
            foreach (var index in new[] { 0, 23, backupBytes.Length - 40, backupBytes.Length - 1 })
            {
                var bytes = (byte[])backupBytes.Clone();
                bytes[index] ^= 1;
                var tampered = Path.Combine(fixture.FullName, "tampered-" + index + ".wsgsf-key");
                File.WriteAllBytes(tampered, bytes);
                var rejectedInput = false;
                try { Run("import", rejected, tampered); }
                catch (Exception e) when (e is InvalidDataException or CryptographicException) { rejectedInput = true; }
                Check(rejectedInput && !File.Exists(rejected), "tampering at offset " + index + " writes no key");
            }

            var oversized = Path.Combine(fixture.FullName, "oversized.wsgsf-key");
            File.WriteAllBytes(oversized, new byte[PortableReleaseKey.MaxSize + 1]);
            Refuse<InvalidDataException>(() => Run("import", rejected, oversized, callback: NoPrompt),
                "oversized backups rejected before prompt");
            Refuse<CryptographicException>(() => Run("import", rejected, backup, expected: ReleasePublicKey.Xml),
                "authenticated but unrelated key cannot replace established public trust");
            Check(!File.Exists(rejected), "rejected alternate key left no DPAPI file");
            var exportRejected = Path.Combine(fixture.FullName, "rejected-export.wsgsf-key");
            Refuse<CryptographicException>(() => Run("export", original, exportRejected, expected: ReleasePublicKey.Xml, callback: NoPrompt),
                "export rejects a DPAPI key not matching the published trust key before prompting");
            Check(!File.Exists(exportRejected), "wrong-key export left no encrypted file");

            Run("import", enrolled, backup);
            Run("verify", enrolled, callback: NoPrompt);
            Pass("same public identity enrolled into a separate local DPAPI store");
            Check(new FileInfo(enrolled).GetAccessControl(AccessControlSections.Access).AreAccessRulesProtected,
                "enrolled file ACL does not inherit broader permissions");
            var dpapiSecond = File.ReadAllBytes(enrolled);
            Refuse<IOException>(() => Run("import", enrolled, backup, callback: NoPrompt),
                "import never replaces an existing key even before prompting");
            Check(File.ReadAllBytes(enrolled).SequenceEqual(dpapiSecond), "refused import leaves local key unchanged");

            var hash = new string('a', 64);
            var release = new JsonObject { ["schema"] = 1, ["product"] = "WSG-Stream-Feeder", ["version"] = "1.3.9", ["sha256"] = hash, ["size"] = 100L };
            File.WriteAllText(manifest, release.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var unsignedManifest = File.ReadAllBytes(manifest);
            Refuse<CryptographicException>(() => Run("sign", enrolled, manifest, expected: ReleasePublicKey.Xml, callback: NoPrompt),
                "direct sign rejects a local key not matching embedded trust");
            Check(File.ReadAllBytes(manifest).SequenceEqual(unsignedManifest), "key mismatch did not mutate manifest even at the byte level");
            Run("sign", enrolled, manifest, callback: NoPrompt);
            var manifestSigned = JsonNode.Parse(File.ReadAllText(manifest))!;
            Check((string?)manifestSigned["keyId"] == ReleaseTrust.Digest(Encoding.UTF8.GetBytes(publicXml)),
                "signed release preserves the exact expected public XML key ID");
            Check(legacy.VerifyData(ReleaseTrust.ReleaseMessage("WSG-Stream-Feeder", "1.3.9", hash, 100),
                    Convert.FromBase64String((string)manifestSigned["signature"]!),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                "UTF-8 BOM input is accepted; newly enrolled key makes an unchanged release-protocol signature");
            var files = new Dictionary<string, string> { ["WSG Stream Feeder.exe"] = hash };
            File.WriteAllText(inventory, new JsonObject { ["schema"] = 1, ["product"] = "WSG-Stream-Feeder", ["version"] = "1.3.9",
                ["files"] = new JsonObject { ["WSG Stream Feeder.exe"] = hash } }.ToJsonString());
            Run("sign", enrolled, inventory, callback: NoPrompt);
            Check(legacy.VerifyData(ReleaseTrust.InventoryMessage("WSG-Stream-Feeder", "1.3.9", files),
                    Convert.FromBase64String((string)JsonNode.Parse(File.ReadAllText(inventory))!["signature"]!),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                "same signature protocol works for package inventory");

            var fakeRepo = Directory.CreateDirectory(Path.Combine(fixture.FullName, "repo")).FullName;
            Directory.CreateDirectory(Path.Combine(fakeRepo, ".git"));
            Refuse<IOException>(() => Run("export", original, Path.Combine(fakeRepo, "inside.wsgsf-key"), callback: NoPrompt),
                "encrypted backup stays out of Git worktrees");
            Refuse<IOException>(() => Run("export", original, @"\\network\share\remote.wsgsf-key", callback: NoPrompt),
                "backup cannot use a network path");
            Check(Directory.GetFiles(fixture.FullName, "*.tmp", SearchOption.AllDirectories).Length == 0,
                "no staging files left");
            Console.WriteLine("All " + checks + " disposable signing checks passed.");
            return 0;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
            var checkedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (fixture.Parent!.FullName.Equals(checkedParent, StringComparison.OrdinalIgnoreCase) &&
                fixture.Name.StartsWith("wsgsf-signing-test-", StringComparison.Ordinal))
                fixture.Delete(recursive: true);
        }
    }
}
