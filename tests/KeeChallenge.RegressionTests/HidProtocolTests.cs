using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using KeeChallenge;

/// <summary>
/// Tests for the direct HID provider: Yubico reference vectors, the full protocol against a
/// simulated YubiKey, every failure path, cancellation, the touch gap, and DLL-load hardening.
/// </summary>
internal static partial class Program
{
    private static readonly byte[] HidSecret1 = Enumerable.Range(1, 20).Select(i => (byte)(i * 11)).ToArray();
    private static readonly byte[] HidSecret2 = Enumerable.Range(1, 20).Select(i => (byte)(255 - i * 7)).ToArray();

    private static byte[] FromHex(string hex)
    {
        return Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
    }

    private static string ToHex(byte[] data) { return BitConverter.ToString(data).Replace("-", ""); }

    /// <summary>Runs <paramref name="body"/> with protocol timing shortened, then restores it.</summary>
    private static void WithHidTiming(TimeSpan gap, TimeSpan deadline, Action body)
    {
        TimeSpan oldGap = OtpHidProtocol.TouchGap, oldDeadline = OtpHidProtocol.OperationDeadline;
        OtpHidProtocol.TouchGap = gap;
        OtpHidProtocol.OperationDeadline = deadline;
        OtpHidProtocol.ResetTouchGapForTests();
        try { body(); }
        finally
        {
            OtpHidProtocol.TouchGap = oldGap;
            OtpHidProtocol.OperationDeadline = oldDeadline;
            OtpHidProtocol.ResetTouchGapForTests();
        }
    }

    private static SimulatedYubiKey NewSimKey()
    {
        SimulatedYubiKey key = new SimulatedYubiKey();
        key.SlotSecrets[0] = HidSecret1;
        key.SlotSecrets[1] = HidSecret2;
        return key;
    }

    private static HidOtpProvider ProviderOn(params SimulatedYubiKey[] keys)
    {
        return new HidOtpProvider(() => keys.Select((k, i) => "sim" + i).ToList(),
            path => keys[int.Parse(path.Substring(3))].Connect());
    }

    private static void TestHidReferenceVectors()
    {
        // Expected values computed with Yubico's own algorithm (yubikit/core/otp.py), not this code.
        byte[] check = System.Text.Encoding.ASCII.GetBytes("123456789");
        Require(OtpHidProtocol.CalculateCrc(check, check.Length) == 0x6F91, "CRC differs from the Yubico reference.");
        Require(OtpHidProtocol.CalculateCrc(new byte[0], 0) == 0xFFFF, "CRC preset differs from the Yubico reference.");

        byte[] data = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        ushort crc = (ushort)~OtpHidProtocol.CalculateCrc(data, data.Length);
        byte[] withCrc = data.Concat(new[] { (byte)(crc & 0xFF), (byte)(crc >> 8) }).ToArray();
        Require(OtpHidProtocol.CalculateCrc(withCrc, withCrc.Length) == OtpHidProtocol.CrcOkResidual, "CRC residual check failed.");

        byte[] payload = Enumerable.Range(0, 64).Select(i => (byte)((i * 7 + 3) & 0xFF)).ToArray();
        Require(ToHex(OtpHidProtocol.FormatFrame(0x38, payload)) ==
            "030A11181F262D343B424950575E656C737A81888F969DA4ABB2B9C0C7CED5DCE3EAF1F8FF060D141B222930373E454C535A61686F767D848B9299A0A7AEB5BC38C186000000",
            "64-byte frame differs from the Yubico reference.");
        Require(ToHex(OtpHidProtocol.FormatFrame(0x30, new byte[] { 0xAA, 0xBB, 0xCC })) ==
            "AABBCC00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000300A69000000",
            "Padded frame differs from the Yubico reference.");
        try
        {
            OtpHidProtocol.FormatFrame(0x30, new byte[65]);
            Require(false, "Oversized payload was framed.");
        }
        catch (ArgumentException) { }

        // Report sequence on the wire: all-zero reports skipped except the first and last.
        WithHidTiming(TimeSpan.Zero, TimeSpan.FromSeconds(30), () =>
        {
            SimulatedYubiKey key = NewSimKey();
            key.RequireTouch = false;
            using (HidOtpProvider p = ProviderOn(key))
            {
                Require(p.Init(), "Init failed: " + p.LastError);
                byte[] response;
                Require(p.ChallengeResponse(YubiSlot.SLOT1, new byte[] { 0xAA, 0xBB, 0xCC }, out response), "Short challenge failed: " + p.LastError);
                string[] wire = key.Writes.Select(ToHex).ToArray();
                Require(wire.Length == 3 && wire[0] == "AABBCC0000000080" && wire[1] == "00300A6900000089" && wire[2] == "00000000000000FF",
                    "Wire reports differ from the Yubico reference: " + string.Join(",", wire));
            }
        });
    }

    private static void TestHidChallengeResponse()
    {
        WithHidTiming(TimeSpan.Zero, TimeSpan.FromSeconds(30), () =>
        {
            foreach (YubiSlot slot in new[] { YubiSlot.SLOT1, YubiSlot.SLOT2 })
            foreach (bool lt64 in new[] { false, true })
            {
                SimulatedYubiKey key = NewSimKey();
                key.SlotVariableLength[slot == YubiSlot.SLOT1 ? 0 : 1] = lt64;
                KeeChallengeProv prov = new KeeChallengeProv { LT64 = lt64 };
                byte[] challenge = prov.GenerateChallenge();
                using (HidOtpProvider p = ProviderOn(key))
                {
                    Require(p.Init(), "Init failed: " + p.LastError);
                    Require(p.FirmwareVersion == new Version(5, 7, 1), "Firmware version not read from status.");
                    byte[] response;
                    Require(p.ChallengeResponse(slot, challenge, out response), slot + "/" + lt64 + ": " + p.LastError);
                    byte[] secret = slot == YubiSlot.SLOT1 ? HidSecret1 : HidSecret2;
                    Require(response.SequenceEqual(prov.GenerateResponse(challenge, secret)),
                        slot + "/" + lt64 + ": response differs from KeeChallenge's software HMAC.");
                    Require(key.TouchWaitReportsServed > 0, "Touch wait was not exercised.");
                    Require(key.Resets == 1, "Device state was not reset after reading the response.");
                    Require(p.LastError == null, "Success left an error.");
                }
                Require(key.ConnectionsOpen == 0, "Provider did not release the device.");
            }
        });
    }

    private static void TestHidFailuresFailClosed()
    {
        var cases = new List<Tuple<string, Action<SimulatedYubiKey>, string>>
        {
            Tuple.Create<string, Action<SimulatedYubiKey>, string>("slot not configured", k => k.SlotSecrets[1] = null, OtpHidProtocol.ErrorRejected),
            Tuple.Create<string, Action<SimulatedYubiKey>, string>("never touched", k => { k.TouchAfterPolls = -1; k.TouchTimeoutPolls = 2; }, OtpHidProtocol.ErrorTouchTimeout),
            Tuple.Create<string, Action<SimulatedYubiKey>, string>("corrupt response CRC", k => k.CorruptResponseCrc = true, OtpHidProtocol.ErrorIntegrity),
            Tuple.Create<string, Action<SimulatedYubiKey>, string>("dropped mid-transfer", k => k.DropMidTransfer = true, OtpHidProtocol.ErrorIncomplete),
            Tuple.Create<string, Action<SimulatedYubiKey>, string>("stuck processing", k => { k.RequireTouch = false; k.StuckProcessing = true; }, OtpHidProtocol.ErrorDeadline),
            Tuple.Create<string, Action<SimulatedYubiKey>, string>("never ready to write", k => k.WriteFlagPolls = 1000, OtpHidProtocol.ErrorNotReady),
        };

        WithHidTiming(TimeSpan.Zero, TimeSpan.FromMilliseconds(400), () =>
        {
            foreach (var c in cases)
            {
                SimulatedYubiKey key = NewSimKey();
                using (HidOtpProvider p = ProviderOn(key))
                {
                    Require(p.Init(), c.Item1 + ": Init failed.");
                    c.Item2(key);
                    byte[] response = null;
                    Stopwatch sw = Stopwatch.StartNew();
                    bool ok = p.ChallengeResponse(YubiSlot.SLOT2, new KeeChallengeProv().GenerateChallenge(), out response);
                    Require(!ok, c.Item1 + ": reported success.");
                    Require(response != null && response.All(b => b == 0), c.Item1 + ": left response bytes.");
                    Require(p.LastError == c.Item3, c.Item1 + ": wrong reason '" + p.LastError + "'.");
                    Require(sw.Elapsed.TotalSeconds < 5, c.Item1 + ": not bounded (" + sw.Elapsed.TotalSeconds + " s).");
                }
            }

            // Unplugged mid-operation and malformed reports: transport failure, no exception escapes.
            foreach (string fault in new[] { "unplug", "short reports" })
            {
                SimulatedYubiKey key = NewSimKey();
                using (HidOtpProvider p = ProviderOn(key))
                {
                    Require(p.Init(), fault + ": Init failed.");
                    if (fault == "unplug") key.Unplugged = true; else key.ShortReports = true;
                    byte[] response;
                    Require(!p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response), fault + ": reported success.");
                    Require(response.All(b => b == 0) && p.LastError == HidOtpProvider.ErrorIo, fault + ": wrong result '" + p.LastError + "'.");
                }
            }

            // Invalid challenges are rejected before anything is written.
            SimulatedYubiKey quiet = NewSimKey();
            using (HidOtpProvider p = ProviderOn(quiet))
            {
                Require(p.Init(), "Init failed.");
                foreach (byte[] bad in new[] { null, new byte[0], new byte[65] })
                {
                    byte[] response;
                    Require(!p.ChallengeResponse(YubiSlot.SLOT2, bad, out response) && p.LastError == HidOtpProvider.ErrorInvalidChallenge,
                        "Invalid challenge accepted.");
                }
                Require(quiet.Writes.Count == 0, "Invalid challenge reached the device.");
            }

            // Not initialized.
            using (HidOtpProvider p = ProviderOn(NewSimKey()))
            {
                byte[] response;
                Require(!p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response) && p.LastError == HidOtpProvider.ErrorNotOpen,
                    "Challenge accepted before Init.");
            }
        });
    }

    private static void TestHidCancel()
    {
        WithHidTiming(TimeSpan.Zero, TimeSpan.FromSeconds(30), () =>
        {
            // RequestCancel from another thread during a touch wait.
            foreach (bool viaCallback in new[] { false, true })
            {
                SimulatedYubiKey key = NewSimKey();
                key.TouchAfterPolls = -1;
                key.TouchTimeoutPolls = 1000;
                using (HidOtpProvider p = ProviderOn(key))
                {
                    Require(p.Init(), "Init failed.");
                    bool flag = false, result = true;
                    byte[] response = null;
                    Thread worker = new Thread(() => result = p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response, () => flag));
                    worker.Start();
                    Stopwatch wait = Stopwatch.StartNew();
                    while (!p.WaitingForTouch && wait.ElapsedMilliseconds < 3000) Thread.Sleep(10);
                    Require(p.WaitingForTouch, "Touch wait not reported.");
                    Stopwatch latency = Stopwatch.StartNew();
                    if (viaCallback) flag = true; else p.RequestCancel();
                    Require(worker.Join(2000), "Cancel did not return.");
                    Require(!result && p.LastError == OtpHidProtocol.ErrorCancelled, "Cancelled operation did not fail cleanly.");
                    Require(latency.ElapsedMilliseconds < 500, "Cancel took " + latency.ElapsedMilliseconds + " ms.");
                    Require(key.Resets >= 1, "Device was not reset after cancel.");
                    Require(!p.WaitingForTouch, "Touch flag left set.");
                }
            }
        });

        // Cancel while held by the touch gap: returns promptly and writes nothing.
        WithHidTiming(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), () =>
        {
            SimulatedYubiKey key = NewSimKey();
            using (HidOtpProvider p = ProviderOn(key))
            {
                byte[] response;
                Require(p.Init() && p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response), "First operation failed.");
                int writes = key.Writes.Count;
                bool result = true;
                Thread worker = new Thread(() => result = p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response));
                worker.Start();
                Thread.Sleep(150);
                Stopwatch latency = Stopwatch.StartNew();
                p.RequestCancel();
                Require(worker.Join(2000) && !result && p.LastError == OtpHidProtocol.ErrorCancelled, "Cancel during the touch gap failed.");
                Require(latency.ElapsedMilliseconds < 500 && key.Writes.Count == writes, "Cancel during the gap was slow or reached the device.");
            }
        });
    }

    private static void TestHidTouchGap()
    {
        WithHidTiming(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(30), () =>
        {
            SimulatedYubiKey key = NewSimKey();
            key.RequireTouch = false;
            byte[] response;
            using (HidOtpProvider p = ProviderOn(key))
                Require(p.Init() && p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response), "First operation failed.");

            // A new provider instance (as each dialog creates) is still held by the process-wide gap.
            int framesBefore = key.FramesReceived;
            Stopwatch sw = Stopwatch.StartNew();
            using (HidOtpProvider p = ProviderOn(key))
                Require(p.Init() && p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response), "Second operation failed.");
            Require(sw.ElapsedMilliseconds >= 450, "Second request was not held by the touch gap (" + sw.ElapsedMilliseconds + " ms).");
            Require(key.FramesReceived == framesBefore + 1, "Second request was not sent.");

            // Failures do not start a gap: nothing was answered.
            OtpHidProtocol.ResetTouchGapForTests();
            key.SlotSecrets[1] = null;
            using (HidOtpProvider p = ProviderOn(key))
                Require(p.Init() && !p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response), "Rejected operation succeeded.");
            key.SlotSecrets[1] = HidSecret2;
            sw.Restart();
            using (HidOtpProvider p = ProviderOn(key))
                Require(p.Init() && p.ChallengeResponse(YubiSlot.SLOT2, new byte[64], out response), "Operation after a failure failed.");
            Require(sw.ElapsedMilliseconds < 450, "A failed operation started a touch gap.");
        });
    }

    private static void TestHidDiscovery()
    {
        Func<IList<string>> none = () => new List<string>();
        SimulatedYubiKey a = NewSimKey(), b = NewSimKey();

        using (HidOtpProvider p = new HidOtpProvider(none, path => { throw new InvalidOperationException("open called"); }))
            Require(!p.Init() && p.LastError == HidOtpProvider.ErrorNoDevice, "No-device case wrong: " + p.LastError);

        using (HidOtpProvider p = ProviderOn(a, b))
            Require(!p.Init() && p.LastError == HidOtpProvider.ErrorMultipleDevices && a.ConnectionsOpen == 0 && b.ConnectionsOpen == 0,
                "Two keys must be refused without opening either.");

        using (HidOtpProvider p = new HidOtpProvider(() => new List<string> { "x" }, path => null))
            Require(!p.Init() && p.LastError == HidOtpProvider.ErrorOpenFailed, "Open-failed case wrong.");

        using (HidOtpProvider p = new HidOtpProvider(() => new List<string> { "x" }, path => { throw new IOException("busy"); }))
            Require(!p.Init() && p.LastError == HidOtpProvider.ErrorOpenFailed, "Open-throws case wrong.");

        using (HidOtpProvider p = new HidOtpProvider(() => { throw new Win32ExceptionStub(); }, path => null))
            Require(!p.Init() && p.LastError == HidOtpProvider.ErrorNoDevice, "Enumeration failure case wrong.");

        SimulatedYubiKey mute = NewSimKey();
        mute.FailStatusRead = true;
        using (HidOtpProvider p = ProviderOn(mute))
            Require(!p.Init() && p.LastError == HidOtpProvider.ErrorNoStatus && mute.ConnectionsOpen == 0,
                "Status failure must close the device.");

        SimulatedYubiKey ok = NewSimKey();
        HidOtpProvider q = ProviderOn(ok);
        Require(q.Init() && ok.ConnectionsOpen == 1, "Single key did not open.");
        Require(q.Init() && ok.ConnectionsOpen == 1, "Re-Init leaked a connection.");
        q.Close();
        q.Dispose();
        q.Dispose();
        Require(ok.ConnectionsOpen == 0, "Close/Dispose did not release the device.");

        // Real Windows enumeration: exercises the P/Invoke structures in this process's bitness.
        // Opens interfaces with zero access and reads attributes only; nothing is sent to any device.
        IList<string> real = Win32OtpHid.FindOtpInterfaces();
        Require(real != null, "Real enumeration returned null.");
        Console.WriteLine("  (real YubiKey OTP interfaces present: {0})", real.Count);
    }

    private sealed class Win32ExceptionStub : Exception { }

    private static void TestHidInKeyEntryAndDatabase()
    {
        WithHidTiming(TimeSpan.Zero, TimeSpan.FromSeconds(30), () =>
        {
            // Full chain: KeePass KeyUtil -> GetKey -> KeyEntry dialog -> HID provider -> protocol -> simulated key.
            foreach (Fixture f in Fixtures)
            using (Sandbox box = new Sandbox())
            using (UiDriver ui = new UiDriver())
            {
                SimulatedYubiKey key = new SimulatedYubiKey();
                key.SlotSecrets[1] = f.Secret;
                key.SlotVariableLength[1] = f.Lt64;
                KeeChallengeProv prov = new KeeChallengeProv { LT64 = f.Lt64, YubikeySlot = YubiSlot.SLOT2 };
                SetFactory(prov, () => ProviderOn(key));
                string db = box.Copy(f);
                KeePassLib.Keys.CompositeKey composite = CreateKeyViaKeePass(prov, db, f.Password);
                Require(CanOpen(db, composite), f.Name + ": did not unlock through the HID protocol.");
                Require(key.ConnectionsOpen == 0, f.Name + ": dialog left the device open.");
                Require(ui.Messages.Count == 0, f.Name + ": unexpected message: " + string.Join(" | ", ui.Messages));
                ui.RequireNoSecretLeak(f.Secret);
                OtpHidProtocol.ResetTouchGapForTests();
            }

            // A specific reason reaches the user through the dialog.
            SimulatedYubiKey unconfigured = NewSimKey();
            unconfigured.SlotSecrets[1] = null;
            KeeChallengeProv p2 = new KeeChallengeProv();
            SetFactory(p2, () => ProviderOn(unconfigured));
            using (UiDriver ui = new UiDriver())
            using (KeyEntry entry = new KeyEntry(p2, p2.GenerateChallenge()))
            {
                Require(entry.ShowDialog() != DialogResult.OK, "Unconfigured slot reported success.");
                Require(ui.Messages.Any(m => m.StartsWith(KeyEntry.ResponseErrorText) && m.Contains(OtpHidProtocol.ErrorRejected)),
                    "The rejection reason did not reach the user.");
            }

            // Two keys: the prompt explains why.
            string shown = null;
            KeeChallengeProv p3 = new KeeChallengeProv();
            SetFactory(p3, () => ProviderOn(NewSimKey(), NewSimKey()));
            using (UiDriver ui = new UiDriver().On<YubiPrompt>(prompt => { shown = prompt.Reason; prompt.Close(); }))
            using (KeyEntry entry = new KeyEntry(p3, p3.GenerateChallenge()))
            {
                Require(entry.ShowDialog() == DialogResult.Abort, "Two-key prompt did not abort when cancelled.");
                Require(shown == HidOtpProvider.ErrorMultipleDevices, "Prompt did not show the two-key reason: " + shown);
            }
        });
    }

    private static void TestDllLoadHardening()
    {
        DefaultDllImportSearchPathsAttribute attr = PluginAssembly.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();
        Require(attr != null && attr.Paths == DllImportSearchPath.System32,
            "Plugin P/Invokes must resolve from System32 only.");

        string[] allowed = { "hid.dll", "setupapi.dll", "kernel32.dll" };
        foreach (Type t in PluginAssembly.GetTypes())
        foreach (MethodInfo m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            DllImportAttribute import = m.GetCustomAttribute<DllImportAttribute>();
            if (import == null) continue;
            Require(allowed.Contains(import.Value.ToLowerInvariant()), "Unexpected native import: " + import.Value + " (" + m.Name + ").");
        }

        string dir = Path.Combine(Path.GetTempPath(), "KeeChallenge-legacy-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "32bit"));
            Directory.CreateDirectory(Path.Combine(dir, "64bit"));
            Require(KeeChallengeExt.FindLegacyNativeFolders(dir).Count == 0, "Empty folders reported as legacy.");
            File.WriteAllBytes(Path.Combine(dir, "64bit", "libykpers-1-1.dll"), new byte[] { 0 });
            IList<string> found = KeeChallengeExt.FindLegacyNativeFolders(dir);
            Require(found.Count == 1 && found[0].EndsWith("64bit"), "Legacy folder not detected.");
            Require(KeeChallengeExt.FindLegacyNativeFolders(null).Count == 0, "Null directory not handled.");
        }
        finally { Directory.Delete(dir, true); }
    }
}
