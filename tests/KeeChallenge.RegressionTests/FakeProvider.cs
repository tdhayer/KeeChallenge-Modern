using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using KeeChallenge;

/// <summary>
/// Software stand-in for a YubiKey configured for HMAC-SHA1 challenge-response.
/// Records every call so tests can assert the provider contract the dialogs rely on.
/// </summary>
internal sealed class FakeProvider : IChallengeResponseProvider
{
    internal enum Behavior { Respond, Fail, Throw, BlockUntilCancel }

    private readonly byte[] secret;
    private readonly bool keyUsesVariableLength;
    private readonly ManualResetEventSlim cancelled = new ManualResetEventSlim(false);
    private readonly ManualResetEventSlim started = new ManualResetEventSlim(false);

    internal FakeProvider(byte[] secret, bool keyUsesVariableLength, Behavior behavior = Behavior.Respond)
    {
        this.secret = (byte[])secret.Clone();
        this.keyUsesVariableLength = keyUsesVariableLength;
        Mode = behavior;
        InitResults = new[] { true };
    }

    internal Behavior Mode { get; set; }
    /// <summary>Successive Init results; the last value repeats.</summary>
    internal bool[] InitResults { get; set; }
    internal int InitCalls;
    internal int ChallengeCalls;
    internal int RequestCancelCalls;
    internal int CloseCalls;
    internal int DisposeCalls;
    internal YubiSlot? LastSlot;
    internal byte[] LastChallenge;
    internal bool Started { get { return started.IsSet; } }
    internal bool Released { get { return CloseCalls > 0 || DisposeCalls > 0; } }

    public uint ResponseLength { get { return 20; } }

    /// <summary>Reason reported on failure; set by tests to check that it reaches the user.</summary>
    public string LastError { get; set; }

    public bool Init()
    {
        int call = Interlocked.Increment(ref InitCalls) - 1;
        return InitResults[Math.Min(call, InitResults.Length - 1)];
    }

    public bool ChallengeResponse(YubiSlot slot, byte[] challenge, out byte[] response, Func<bool> shouldCancel = null)
    {
        Interlocked.Increment(ref ChallengeCalls);
        LastSlot = slot;
        LastChallenge = (byte[])challenge.Clone();
        response = new byte[20];
        started.Set();

        switch (Mode)
        {
            case Behavior.Respond:
                response = Compute(challenge);
                return true;
            case Behavior.Fail:
                return false;
            case Behavior.Throw:
                throw new IOException("Simulated device failure");
            case Behavior.BlockUntilCancel:
                // Bounded so a broken cancel path fails the test instead of hanging it.
                cancelled.Wait(TimeSpan.FromSeconds(30));
                return false;
            default:
                throw new InvalidOperationException();
        }
    }

    /// <summary>
    /// What a YubiKey slot returns. In variable-length mode the key strips trailing
    /// bytes equal to the final byte before computing the HMAC; in fixed mode it uses
    /// all 64 bytes.
    /// </summary>
    internal byte[] Compute(byte[] challenge)
    {
        int length = challenge.Length;
        if (keyUsesVariableLength)
        {
            byte pad = challenge[challenge.Length - 1];
            while (length > 0 && challenge[length - 1] == pad) --length;
        }

        using (HMACSHA1 hmac = new HMACSHA1(secret))
            return hmac.ComputeHash(challenge.Take(length).ToArray());
    }

    public void RequestCancel()
    {
        Interlocked.Increment(ref RequestCancelCalls);
        cancelled.Set();
    }

    public void Close() { Interlocked.Increment(ref CloseCalls); }

    public void Dispose() { Interlocked.Increment(ref DisposeCalls); }
}
