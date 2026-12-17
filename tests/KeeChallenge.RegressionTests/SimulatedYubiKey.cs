using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using KeeChallenge;

/// <summary>
/// Device side of the YubiKey OTP HID protocol, for driving the real HID provider and
/// protocol code without hardware. Behavior follows the host logic in Yubico's
/// yubikit/core/otp.py, which the provider implements.
/// </summary>
internal sealed class SimulatedYubiKey
{
    private enum State { Idle, WaitingTouch, Processing, Responding }

    private readonly object sync = new object();
    private readonly byte[] frame = new byte[OtpHidProtocol.FrameSize];
    private State state = State.Idle;
    private int pollsInState;
    private int writeFlagRemaining;
    private byte[] pendingResponse;
    private int responseSeq;
    private int connectionsOpen;

    // Configuration
    internal readonly byte[][] SlotSecrets = new byte[2][];
    internal readonly bool[] SlotVariableLength = new bool[2];
    internal bool RequireTouch = true;
    /// <summary>Touch happens on this touch-wait poll; -1 means never.</summary>
    internal int TouchAfterPolls = 2;
    /// <summary>Untouched touch-wait polls before the key gives up.</summary>
    internal int TouchTimeoutPolls = 6;
    internal int ProcessingPolls = 1;
    internal int WriteFlagPolls = 1;

    // Fault injection
    internal bool CorruptResponseCrc;
    internal bool DropMidTransfer;
    internal bool StuckProcessing;
    internal bool Unplugged;
    internal bool ShortReports;
    internal bool FailStatusRead;

    // Observations
    internal int Resets;
    internal int FramesReceived;
    internal int TouchWaitReportsServed;
    internal readonly List<byte[]> Writes = new List<byte[]>();
    internal int ConnectionsDisposed;
    internal int ConnectionsOpen { get { return connectionsOpen; } }

    internal IOtpHidTransport Connect()
    {
        Interlocked.Increment(ref connectionsOpen);
        return new Connection(this);
    }

    internal static byte[] Hmac(byte[] secret, byte[] payload64, bool variableLength)
    {
        int length = payload64.Length;
        if (variableLength)
        {
            byte pad = payload64[length - 1];
            while (length > 0 && payload64[length - 1] == pad) --length;
        }
        using (HMACSHA1 h = new HMACSHA1(secret))
            return h.ComputeHash(payload64.Take(length).ToArray());
    }

    private void OnSend(byte[] report)
    {
        lock (sync)
        {
            if (Unplugged) throw new OtpHidTransportException("Simulated unplug.");
            Writes.Add((byte[])report.Clone());
            byte flag = report[OtpHidProtocol.FeatureReportDataSize];
            if ((flag & 0x80) == 0) return;
            int seq = flag & 0x7F;
            if (seq > 9)
            {
                ++Resets;
                state = State.Idle;
                pendingResponse = null;
                return;
            }
            if (seq == 0) Array.Clear(frame, 0, frame.Length);
            Array.Copy(report, 0, frame, seq * 7, 7);
            writeFlagRemaining = WriteFlagPolls;
            if (seq == 9) ProcessFrame();
        }
    }

    private void ProcessFrame()
    {
        ++FramesReceived;
        byte[] payload = frame.Take(OtpHidProtocol.SlotDataSize).ToArray();
        ushort crc = (ushort)(frame[65] | (frame[66] << 8));
        int slot = frame[64] == OtpHidProtocol.SlotChalHmac1 ? 0 : frame[64] == OtpHidProtocol.SlotChalHmac2 ? 1 : -1;
        if (crc != OtpHidProtocol.CalculateCrc(payload, payload.Length) || slot < 0 || SlotSecrets[slot] == null)
        {
            state = State.Idle; // rejected: host sees status 0 with no data
            return;
        }

        byte[] hmac = Hmac(SlotSecrets[slot], payload, SlotVariableLength[slot]);
        ushort rc = (ushort)~OtpHidProtocol.CalculateCrc(hmac, hmac.Length);
        if (CorruptResponseCrc) rc ^= 0x0100;
        pendingResponse = hmac.Concat(new[] { (byte)(rc & 0xFF), (byte)(rc >> 8) }).ToArray();
        responseSeq = 0;
        pollsInState = 0;
        state = RequireTouch ? State.WaitingTouch : State.Processing;
    }

    private byte[] OnReceive()
    {
        lock (sync)
        {
            if (Unplugged) throw new OtpHidTransportException("Simulated unplug.");
            if (ShortReports) return new byte[7];
            byte[] r = { 0, 5, 7, 1, 1, 0, 0, 0 };

            if (writeFlagRemaining > 0) { --writeFlagRemaining; r[7] = OtpHidProtocol.SlotWriteFlag; return r; }

            switch (state)
            {
                case State.Idle:
                    return r;
                case State.WaitingTouch:
                    ++pollsInState;
                    ++TouchWaitReportsServed;
                    if (TouchAfterPolls >= 0 && pollsInState >= TouchAfterPolls) { state = State.Processing; pollsInState = 0; }
                    else if (TouchAfterPolls < 0 && pollsInState > TouchTimeoutPolls) { state = State.Idle; pendingResponse = null; return r; }
                    r[7] = (byte)(OtpHidProtocol.RespTimeoutWaitFlag | 0x0F);
                    return r;
                case State.Processing:
                    if (!StuckProcessing && ++pollsInState >= ProcessingPolls) state = State.Responding;
                    r[7] = 0x01; // busy, no flags
                    return r;
                case State.Responding:
                    if (responseSeq * 7 < pendingResponse.Length)
                    {
                        if (DropMidTransfer && responseSeq == 2) { state = State.Idle; pendingResponse = null; return r; }
                        for (int i = 0; i < 7; ++i)
                        {
                            int idx = responseSeq * 7 + i;
                            r[i] = idx < pendingResponse.Length ? pendingResponse[idx] : (byte)0;
                        }
                        r[7] = (byte)(OtpHidProtocol.RespPendingFlag | responseSeq);
                        ++responseSeq;
                        return r;
                    }
                    r[7] = OtpHidProtocol.RespPendingFlag; // sequence 0: transmission complete
                    return r;
            }
            return r;
        }
    }

    private sealed class Connection : IOtpHidTransport
    {
        private readonly SimulatedYubiKey device;
        private bool disposed;
        private bool statusReadDone;

        internal Connection(SimulatedYubiKey device) { this.device = device; }

        public byte[] Receive()
        {
            if (disposed) throw new ObjectDisposedException("SimulatedYubiKey.Connection");
            if (!statusReadDone) { statusReadDone = true; if (device.FailStatusRead) throw new OtpHidTransportException("Simulated status failure."); }
            return device.OnReceive();
        }

        public void Send(byte[] report)
        {
            if (disposed) throw new ObjectDisposedException("SimulatedYubiKey.Connection");
            device.OnSend(report);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Interlocked.Increment(ref device.ConnectionsDisposed);
            Interlocked.Decrement(ref device.connectionsOpen);
        }
    }
}
