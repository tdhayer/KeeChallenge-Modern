using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KeeChallenge;

/// <summary>
/// Tests for the provider seam: the key-entry dialog must work with any
/// IChallengeResponseProvider and honor the contract a replacement provider must meet.
/// </summary>
internal static partial class Program
{
    private static readonly byte[] SeamSecret = Enumerable.Range(100, 20).Select(i => (byte)i).ToArray();
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static void SetFactory(KeeChallengeProv prov, Func<IChallengeResponseProvider> factory)
    {
        typeof(KeeChallengeProv).GetProperty("ProviderFactory", AnyInstance).SetValue(prov, factory);
    }

    private static void InvokePrivate(object target, string method)
    {
        target.GetType().GetMethod(method, AnyInstance).Invoke(target, new object[] { null, EventArgs.Empty });
    }

    private static void TestProviderFactory()
    {
        KeeChallengeProv prov = new KeeChallengeProv();
        PropertyInfo factory = typeof(KeeChallengeProv).GetProperty("ProviderFactory", AnyInstance);
        Require(factory != null && !factory.GetMethod.IsPublic && !factory.SetMethod.IsPublic,
            "Provider factory must exist and must not be public.");

        MethodInfo create = typeof(KeeChallengeProv).GetMethod("CreateProvider", AnyInstance);
        using (IChallengeResponseProvider provider = (IChallengeResponseProvider)create.Invoke(prov, null))
            Require(provider is HidOtpProvider, "Default factory must build the HID provider.");

        try
        {
            factory.SetValue(prov, null);
            Require(false, "A null factory was accepted.");
        }
        catch (TargetInvocationException ex) { Require(ex.InnerException is ArgumentNullException, "Wrong null-factory error."); }

        SetFactory(prov, () => null);
        try
        {
            create.Invoke(prov, null);
            Require(false, "A factory returning no provider was accepted.");
        }
        catch (TargetInvocationException ex) { Require(ex.InnerException is InvalidOperationException, "Wrong no-provider error."); }
    }

    private static void TestKeyEntrySuccess()
    {
        foreach (YubiSlot slot in new[] { YubiSlot.SLOT1, YubiSlot.SLOT2 })
        foreach (bool lt64 in new[] { false, true })
        {
            KeeChallengeProv prov = new KeeChallengeProv { YubikeySlot = slot, LT64 = lt64 };
            FakeProvider fake = new FakeProvider(SeamSecret, lt64);
            SetFactory(prov, () => fake);
            byte[] challenge = prov.GenerateChallenge();
            byte[] snapshot = (byte[])challenge.Clone();

            using (UiDriver ui = new UiDriver())
            using (KeyEntry entry = new KeyEntry(prov, challenge))
            {
                Require(entry.ShowDialog() == DialogResult.OK, "Key entry did not succeed with a responding provider.");
                Require(entry.Response.SequenceEqual(prov.GenerateResponse(challenge, SeamSecret)),
                    "Provider response does not match the software HMAC for this mode.");
                Require(fake.LastSlot == slot, "Configured slot was not passed to the provider.");
                Require(fake.LastChallenge.SequenceEqual(snapshot) && challenge.SequenceEqual(snapshot),
                    "Challenge was altered on the way to the provider.");
                Require(fake.InitCalls == 1 && fake.ChallengeCalls == 1, "Unexpected provider call count.");
                Require(fake.Released, "Provider was not released after success.");
                Require(ui.Messages.Count == 0, "Success path showed a message.");
            }
        }
    }

    private static void TestKeyEntryMismatchedMode()
    {
        // A key in fixed 64-byte mode answering a variable-length challenge must not
        // produce the response KeeChallenge expects.
        KeeChallengeProv prov = new KeeChallengeProv { LT64 = true };
        FakeProvider fake = new FakeProvider(SeamSecret, keyUsesVariableLength: false);
        byte[] challenge = prov.GenerateChallenge();
        Require(!fake.Compute(challenge).SequenceEqual(prov.GenerateResponse(challenge, SeamSecret)),
            "Fixed-mode and variable-length responses must differ.");
    }

    private static void TestKeyEntryDeviceErrors()
    {
        foreach (FakeProvider.Behavior behavior in new[] { FakeProvider.Behavior.Fail, FakeProvider.Behavior.Throw })
        {
            KeeChallengeProv prov = new KeeChallengeProv();
            FakeProvider fake = new FakeProvider(SeamSecret, false, behavior) { LastError = "Simulated reason." };
            SetFactory(prov, () => fake);
            using (UiDriver ui = new UiDriver())
            using (KeyEntry entry = new KeyEntry(prov, prov.GenerateChallenge()))
            {
                Require(entry.ShowDialog() != DialogResult.OK, behavior + ": failed device reported success.");
                Require(entry.Response.All(b => b == 0), behavior + ": failed device produced a response.");
                // A returned failure carries the provider's reason; an exception shows the generic text only.
                string expected = behavior == FakeProvider.Behavior.Fail
                    ? KeyEntry.ResponseErrorText + KeePassLib.Utility.MessageService.NewParagraph + "Simulated reason."
                    : KeyEntry.ResponseErrorText;
                Require(ui.Messages.Contains(expected), behavior + ": wrong warning: " + string.Join(" | ", ui.Messages));
                Require(fake.Released, behavior + ": provider not released.");
                ui.RequireNoSecretLeak(SeamSecret);
            }
        }
    }

    private static void TestKeyEntryAbort()
    {
        KeeChallengeProv prov = new KeeChallengeProv();
        FakeProvider fake = new FakeProvider(SeamSecret, false, FakeProvider.Behavior.BlockUntilCancel);
        SetFactory(prov, () => fake);
        using (UiDriver ui = new UiDriver())
        using (KeyEntry entry = new KeyEntry(prov, prov.GenerateChallenge()))
        {
            bool aborted = false;
            Stopwatch sw = new Stopwatch();
            ui.Tick = () =>
            {
                if (!aborted && fake.Started)
                {
                    aborted = true;
                    sw.Start();
                    InvokePrivate(entry, "AbortButton_Click");
                }
            };
            Require(entry.ShowDialog() != DialogResult.OK, "Aborted entry reported success.");
            sw.Stop();
            Require(aborted, "Provider call never started.");
            Require(fake.RequestCancelCalls >= 1, "Abort did not cancel the in-flight provider call.");
            Require(sw.ElapsedMilliseconds < 3000, "Abort took too long: " + sw.ElapsedMilliseconds + " ms.");
            Require(fake.Released, "Provider not released after abort.");
            Require(entry.Response.All(b => b == 0), "Aborted entry produced a response.");
            Require(ui.Messages.Count == 0, "Abort showed an error message.");
        }
    }

    private static void TestKeyEntryTimeout()
    {
        KeeChallengeProv prov = new KeeChallengeProv();
        FakeProvider fake = new FakeProvider(SeamSecret, false, FakeProvider.Behavior.BlockUntilCancel);
        SetFactory(prov, () => fake);
        using (UiDriver ui = new UiDriver())
        using (KeyEntry entry = new KeyEntry(prov, prov.GenerateChallenge()))
        {
            Stopwatch sw = Stopwatch.StartNew();
            Require(entry.ShowDialog() != DialogResult.OK, "Timed-out entry reported success.");
            sw.Stop();
            Require(sw.Elapsed.TotalSeconds >= 14 && sw.Elapsed.TotalSeconds < 20,
                "Touch wait is not bounded by the 15-second countdown: " + sw.Elapsed.TotalSeconds + " s.");
            Require(fake.RequestCancelCalls >= 1, "Timeout did not cancel the in-flight provider call.");
            Require(fake.Released, "Provider not released after timeout.");
        }
    }

    private static void TestKeyEntryDeviceAbsent()
    {
        // Cancel at the prompt.
        KeeChallengeProv prov = new KeeChallengeProv();
        FakeProvider fake = new FakeProvider(SeamSecret, false) { InitResults = new[] { false } };
        SetFactory(prov, () => fake);
        using (UiDriver ui = new UiDriver().On<YubiPrompt>(p => p.Close()))
        using (KeyEntry entry = new KeyEntry(prov, prov.GenerateChallenge()))
        {
            Require(entry.ShowDialog() == DialogResult.Abort, "Cancelled device prompt did not abort.");
            Require(!entry.RecoveryMode, "Cancel was treated as a recovery request.");
            Require(fake.ChallengeCalls == 0, "Challenge sent although Init failed.");
            Require(fake.Released, "Provider not released after a failed Init.");
        }

        // Choose recovery mode at the prompt.
        fake = new FakeProvider(SeamSecret, false) { InitResults = new[] { false } };
        SetFactory(prov, () => fake);
        using (UiDriver ui = new UiDriver().On<YubiPrompt>(p => InvokePrivate(p, "RecoveryButton_Click")))
        using (KeyEntry entry = new KeyEntry(prov, prov.GenerateChallenge()))
        {
            Require(entry.ShowDialog() == DialogResult.Abort, "Recovery choice did not abort key entry.");
            Require(entry.RecoveryMode, "Recovery choice was not reported.");
        }

        // Retry after plugging in.
        fake = new FakeProvider(SeamSecret, false) { InitResults = new[] { false, true } };
        SetFactory(prov, () => fake);
        using (UiDriver ui = new UiDriver().On<YubiPrompt>(p => p.DialogResult = DialogResult.Retry))
        using (KeyEntry entry = new KeyEntry(prov, prov.GenerateChallenge()))
        {
            Require(entry.ShowDialog() == DialogResult.OK, "Retry after connecting the device did not succeed.");
            Require(fake.InitCalls == 2, "Retry did not re-initialize the provider.");
        }
    }

    private static void TestKeyEntryFactoryFailure()
    {
        KeeChallengeProv prov = new KeeChallengeProv();
        SetFactory(prov, () => { throw new InvalidOperationException("Simulated provider construction failure"); });
        using (UiDriver ui = new UiDriver())
        using (KeyEntry entry = new KeyEntry(prov, prov.GenerateChallenge()))
        {
            Require(entry.ShowDialog() == DialogResult.Abort, "Provider construction failure did not fail closed.");
            Require(entry.Response.All(b => b == 0), "Construction failure produced a response.");
            Require(ui.Messages.Any(m => m.StartsWith("Error connecting to YubiKey.")), "No warning shown.");
        }
    }
}
