using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using KeeChallenge;
using KeePass.Util;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;

/// <summary>
/// Database-level tests: real KeePassLib open through KeePass's own key-provider path
/// (KeyUtil.CreateKey), the plugin's real sidecar handling, and a software provider.
/// </summary>
internal static partial class Program
{
    internal static string RepoRoot;

    private sealed class Fixture
    {
        internal string Name;
        internal string SecretHex;
        internal bool Lt64;
        internal string Password;
        internal byte[] Secret { get { return Enumerable.Range(0, 20).Select(i => Convert.ToByte(SecretHex.Substring(i * 2, 2), 16)).ToArray(); } }
    }

    // Must match Fixtures/README.md. These are published test secrets.
    private static readonly Fixture[] Fixtures =
    {
        new Fixture { Name = "v2.0.9-lt64-off", SecretHex = "00112233445566778899AABBCCDDEEFF00112233", Lt64 = false },
        new Fixture { Name = "v2.0.9-lt64-on", SecretHex = "0123456789ABCDEF0123456789ABCDEF01234567", Lt64 = true },
        new Fixture { Name = "v2.0.9-lt64-off-with-password", SecretHex = "F0E1D2C3B4A5968778695A4B3C2D1E0FF0E1D2C3", Lt64 = false, Password = "fixture-master-pw" },
        new Fixture { Name = "v1.5-format-lt64-on", SecretHex = "DEADBEEFCAFEBABE0011223344556677DEADBEEF", Lt64 = true },
        new Fixture { Name = "v1.0-format", SecretHex = "13579BDF2468ACE013579BDF2468ACE013579BDF", Lt64 = false }
    };

    private const string ReadError = "Error: metadata could not be read correctly. Reverting to Recovery Mode.";

    private sealed class Sandbox : IDisposable
    {
        internal readonly string Dir = Path.Combine(Path.GetTempPath(), "KeeChallenge-db-" + Guid.NewGuid().ToString("N"));
        internal Sandbox() { Directory.CreateDirectory(Dir); }

        /// <summary>Copies a fixture pair in; returns the database path.</summary>
        internal string Copy(Fixture f, string dbName = null)
        {
            string name = dbName ?? (f.Name + ".kdbx");
            string db = Path.Combine(Dir, name);
            File.Copy(Path.Combine(RepoRoot, "tests", "KeeChallenge.RegressionTests", "Fixtures", f.Name + ".kdbx"), db);
            string sidecar = KeeChallengeSidecar(db);
            File.Copy(Path.Combine(RepoRoot, "tests", "KeeChallenge.RegressionTests", "Fixtures", f.Name + ".xml"), sidecar);
            return db;
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string KeeChallengeSidecar(string db)
    {
        return db.Substring(0, db.Length - ".kdbx".Length) + ".xml";
    }

    /// <summary>
    /// Builds the composite key exactly as KeePass does for the unlock dialog, which calls
    /// the registered provider's GetKey. Returns null if KeePass produced no key.
    /// </summary>
    private static CompositeKey CreateKeyViaKeePass(KeeChallengeProv prov, string dbPath, string password)
    {
        MethodInfo create = typeof(KeyUtil).GetMethod("CreateKey", BindingFlags.Static | BindingFlags.NonPublic,
            null, new[] { typeof(byte[]), typeof(string), typeof(bool), typeof(IOConnectionInfo), typeof(bool), typeof(bool) }, null);
        Require(create != null, "KeePass KeyUtil.CreateKey signature changed; update the harness.");
        KeePass.Program.KeyProviderPool.Add(prov);
        try
        {
            byte[] pw = password == null ? null : Encoding.UTF8.GetBytes(password);
            return (CompositeKey)create.Invoke(null, new object[] { pw, KeeChallengeProv.m_name, false,
                IOConnectionInfo.FromPath(dbPath), false, false });
        }
        finally
        {
            KeePass.Program.KeyProviderPool.Remove(prov);
        }
    }

    private static KeeChallengeProv ProviderFor(FakeProvider fake, bool lt64)
    {
        KeeChallengeProv prov = new KeeChallengeProv { LT64 = lt64 };
        SetFactory(prov, () => fake);
        return prov;
    }

    private static string OpenAndReadTitle(string dbPath, CompositeKey key)
    {
        PwDatabase db = new PwDatabase();
        db.Open(IOConnectionInfo.FromPath(dbPath), key, null);
        try
        {
            return db.RootGroup.GetEntries(true).Single().Strings.ReadSafe(PwDefs.TitleField);
        }
        finally { db.Close(); }
    }

    private static bool CanOpen(string dbPath, CompositeKey key)
    {
        if (key == null) return false;
        try { OpenAndReadTitle(dbPath, key); return true; }
        catch (InvalidCompositeKeyException) { return false; }
    }

    private static void RequireSidecarHasNoSecret(string sidecar, byte[] secret)
    {
        string text = File.ReadAllText(sidecar);
        string hex = BitConverter.ToString(secret).Replace("-", "");
        Require(text.IndexOf(hex, StringComparison.OrdinalIgnoreCase) < 0 &&
            !text.Contains(Convert.ToBase64String(secret)), "Plaintext secret written to the sidecar.");
    }

    private static string ChallengeOf(string sidecar)
    {
        System.Xml.XmlDocument doc = new System.Xml.XmlDocument { XmlResolver = null };
        doc.Load(sidecar);
        return doc.SelectSingleNode("/data/challenge").InnerText.Trim();
    }

    private static void TestGoldenFixturesUnlock()
    {
        foreach (Fixture f in Fixtures)
        using (Sandbox box = new Sandbox())
        using (UiDriver ui = new UiDriver())
        {
            string db = box.Copy(f);
            string sidecar = KeeChallengeSidecar(db);
            byte[] dbBefore = File.ReadAllBytes(db);

            // Unlock twice: the second unlock proves the rotated sidecar written by this build is valid.
            for (int round = 1; round <= 2; ++round)
            {
                string challengeBefore = ChallengeOf(sidecar);
                FakeProvider fake = new FakeProvider(f.Secret, f.Lt64);
                CompositeKey key = CreateKeyViaKeePass(ProviderFor(fake, f.Lt64), db, f.Password);
                Require(key != null, f.Name + " round " + round + ": KeePass produced no key.");
                Require(OpenAndReadTitle(db, key) == "Fixture " + f.Name, f.Name + ": wrong database content.");
                Require(ChallengeOf(sidecar) != challengeBefore, f.Name + ": challenge was not rotated after unlock.");
                Require(fake.Released, f.Name + ": provider not released.");
                RequireSidecarHasNoSecret(sidecar, f.Secret);
            }

            Require(File.ReadAllBytes(db).SequenceEqual(dbBefore), f.Name + ": unlocking modified the database file.");
            Require(ui.Messages.Count == 0, f.Name + ": unexpected message: " + string.Join(" | ", ui.Messages));
            ui.RequireNoSecretLeak(f.Secret);
        }
    }

    private static void TestWrongKeyRejected()
    {
        Fixture f = Fixtures[0];
        byte[] wrong = f.Secret.Select(b => (byte)(b ^ 0x5A)).ToArray();
        // A different YubiKey, and the right YubiKey in the wrong challenge mode.
        foreach (FakeProvider fake in new[] { new FakeProvider(wrong, f.Lt64), new FakeProvider(f.Secret, !f.Lt64) })
        using (Sandbox box = new Sandbox())
        using (UiDriver ui = new UiDriver())
        {
            string db = box.Copy(f);
            string sidecar = KeeChallengeSidecar(db);
            byte[] before = File.ReadAllBytes(sidecar);
            CompositeKey key = CreateKeyViaKeePass(ProviderFor(fake, f.Lt64), db, null);
            Require(!CanOpen(db, key), "Database opened with the wrong YubiKey response.");
            Require(ui.Messages.Contains("Incorrect response from YubiKey."), "Wrong-key warning not shown.");
            Require(File.ReadAllBytes(sidecar).SequenceEqual(before), "Rejected unlock modified the sidecar.");
            ui.RequireNoSecretLeak(f.Secret);
        }

        // LT64 fixture answered by a key in fixed mode.
        Fixture lt = Fixtures[1];
        using (Sandbox box = new Sandbox())
        using (UiDriver ui = new UiDriver())
        {
            string db = box.Copy(lt);
            byte[] before = File.ReadAllBytes(KeeChallengeSidecar(db));
            CompositeKey key = CreateKeyViaKeePass(ProviderFor(new FakeProvider(lt.Secret, false), lt.Lt64), db, null);
            Require(!CanOpen(db, key), "LT64 database opened by a fixed-mode key.");
            Require(File.ReadAllBytes(KeeChallengeSidecar(db)).SequenceEqual(before), "Rejected unlock modified the sidecar.");
        }
    }

    private static void TestDatabaseExtensionHandling()
    {
        string sidecar;
        object[] args = { "C:\\x\\Vault.KDBX", null };
        MethodInfo map = typeof(KeeChallengeProv).GetMethod("TryGetMetadataPath", BindingFlags.Static | BindingFlags.NonPublic);
        foreach (KeyValuePair<string, string> c in new Dictionary<string, string>
        {
            { "C:\\x\\Vault.kdbx", "C:\\x\\Vault.xml" },
            { "C:\\x\\Vault.KDBX", "C:\\x\\Vault.xml" },
            { "C:\\x\\Vault.KdBx", "C:\\x\\Vault.xml" },
            { "C:\\x.kdbx\\Vault.kdbx", "C:\\x.kdbx\\Vault.xml" },
            { "https://host/share/Vault.kdbx", "https://host/share/Vault.xml" },
            { "C:\\x\\Vault.kdb", null },
            { "C:\\x\\Vault.kdbx.bak", null },
            { "C:\\x\\Vault.xml", null },
            { "", null }
        })
        {
            args = new object[] { c.Key, null };
            bool ok = (bool)map.Invoke(null, args);
            sidecar = (string)args[1];
            Require(ok == (c.Value != null) && sidecar == c.Value, "Wrong sidecar mapping for '" + c.Key + "': " + sidecar);
        }

        // End to end: an upper-case extension unlocks.
        Fixture f = Fixtures[0];
        using (Sandbox box = new Sandbox())
        using (UiDriver ui = new UiDriver())
        {
            string db = box.Copy(f, "UPPER.KDBX");
            CompositeKey key = CreateKeyViaKeePass(ProviderFor(new FakeProvider(f.Secret, f.Lt64), f.Lt64), db, null);
            Require(CanOpen(db, key), "Upper-case .KDBX database did not unlock.");
        }

        // A non-.kdbx path is rejected without touching the disk.
        using (Sandbox box = new Sandbox())
        using (UiDriver ui = new UiDriver())
        {
            string db = Path.Combine(box.Dir, "legacy.kdb");
            File.WriteAllBytes(db, new byte[] { 1, 2, 3 });
            FakeProvider fake = new FakeProvider(f.Secret, false);
            byte[] result = ProviderFor(fake, false).GetKey(new KeyProviderQueryContext(IOConnectionInfo.FromPath(db), false, false));
            Require(result == null, "Non-.kdbx database produced a key.");
            Require(ui.Messages.Contains("Invalid database. KeeChallenge only works with .kdbx files."), "No warning for .kdb.");
            Require(Directory.GetFiles(box.Dir).Length == 1 && fake.InitCalls == 0, "Rejected path touched disk or device.");
        }
    }

    private static void TestBadSidecarsFailClosed()
    {
        Fixture f = Fixtures[0];
        string good;
        using (StreamReader r = new StreamReader(Path.Combine(RepoRoot, "tests", "KeeChallenge.RegressionTests", "Fixtures", f.Name + ".xml")))
            good = r.ReadToEnd();
        Func<string, string, string, string> swap = (xml, element, value) =>
            System.Text.RegularExpressions.Regex.Replace(xml, "<" + element + ">[^<]*</" + element + ">", "<" + element + ">" + value + "</" + element + ">");

        Dictionary<string, string> cases = new Dictionary<string, string>
        {
            { "missing", null },
            { "empty", "" },
            { "not xml", "this is not xml" },
            { "truncated", good.Substring(0, good.Length / 2) },
            { "dtd", "<?xml version=\"1.0\"?><!DOCTYPE data [<!ENTITY x \"y\">]>" + good.Substring(good.IndexOf("<data>", StringComparison.Ordinal)) },
            { "oversized", good.Replace("</data>", "<!--" + new string('A', 70 * 1024) + "--></data>") },
            { "bad base64", swap(good, "encrypted", "!!!not-base64!!!") },
            { "short iv", swap(good, "iv", Convert.ToBase64String(new byte[15])) },
            { "short challenge", swap(good, "challenge", Convert.ToBase64String(new byte[32])) },
            { "short verification", swap(good, "verification", Convert.ToBase64String(new byte[31])) },
            { "oversized ciphertext", swap(good, "encrypted", Convert.ToBase64String(new byte[512])) },
            { "bad lt64", swap(good, "lt64", "maybe") },
            { "no challenge", swap(good, "challenge", "") }
        };

        foreach (KeyValuePair<string, string> c in cases)
        using (Sandbox box = new Sandbox())
        using (UiDriver ui = new UiDriver().On<RecoveryMode>(r => r.Close()))
        {
            string db = box.Copy(f);
            string sidecar = KeeChallengeSidecar(db);
            if (c.Value == null) File.Delete(sidecar); else File.WriteAllText(sidecar, c.Value);
            byte[] before = c.Value == null ? null : File.ReadAllBytes(sidecar);
            FakeProvider fake = new FakeProvider(f.Secret, f.Lt64);
            CompositeKey key = CreateKeyViaKeePass(ProviderFor(fake, f.Lt64), db, null);
            Require(!CanOpen(db, key), c.Key + ": database opened from bad metadata.");
            Require(ui.Messages.Contains(ReadError), c.Key + ": read-error warning not shown.");
            Require(fake.ChallengeCalls == 0, c.Key + ": challenge sent from rejected metadata.");
            Require(c.Value == null ? !File.Exists(sidecar) : File.ReadAllBytes(sidecar).SequenceEqual(before),
                c.Key + ": rejected metadata was modified or created.");
        }

        // Well-formed but tampered: wrong ciphertext and wrong verifier.
        foreach (string element in new[] { "encrypted", "verification" })
        using (Sandbox box = new Sandbox())
        using (UiDriver ui = new UiDriver())
        {
            string db = box.Copy(f);
            string sidecar = KeeChallengeSidecar(db);
            System.Xml.XmlDocument doc = new System.Xml.XmlDocument { XmlResolver = null, PreserveWhitespace = true };
            doc.Load(sidecar);
            System.Xml.XmlNode node = doc.SelectSingleNode("//" + element);
            byte[] value = Convert.FromBase64String(node.InnerText.Trim());
            value[0] ^= 0xFF;
            node.InnerText = Convert.ToBase64String(value);
            doc.Save(sidecar);
            byte[] before = File.ReadAllBytes(sidecar);
            CompositeKey key = CreateKeyViaKeePass(ProviderFor(new FakeProvider(f.Secret, f.Lt64), f.Lt64), db, null);
            Require(!CanOpen(db, key), element + " tampered: database opened.");
            Require(ui.Messages.Contains("Incorrect response from YubiKey."), element + " tampered: no warning.");
            Require(File.ReadAllBytes(sidecar).SequenceEqual(before), element + " tampered: sidecar modified.");
            ui.RequireNoSecretLeak(f.Secret);
        }
    }
}
