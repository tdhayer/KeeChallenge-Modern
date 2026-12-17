using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using KeePassLib.Utility;

/// <summary>
/// Drives modal UI from the test thread so dialog paths can run headless.
/// A WinForms timer fires inside every nested modal loop on this thread; on each tick
/// it applies the registered form actions and closes native message boxes. Every
/// KeePass message and every trace line is recorded for assertions.
/// </summary>
internal sealed class UiDriver : IDisposable
{
    private const uint WM_CLOSE = 0x0010;
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    private readonly Timer timer;
    private readonly uint threadId;
    private readonly List<KeyValuePair<Type, Action<Form>>> formActions = new List<KeyValuePair<Type, Action<Form>>>();
    private readonly HashSet<Form> handled = new HashSet<Form>();
    private readonly StringWriter trace = new StringWriter();
    private readonly TextWriterTraceListener listener;
    private readonly EventHandler<MessageServiceEventArgs> onMessage;

    internal readonly List<string> Messages = new List<string>();
    internal int MessageBoxesClosed;
    internal Action Tick;

    internal UiDriver()
    {
        threadId = GetCurrentThreadId();
        onMessage = (s, e) => Messages.Add(e.Text ?? string.Empty);
        MessageService.MessageShowing += onMessage;
        listener = new TextWriterTraceListener(trace);
        System.Diagnostics.Trace.Listeners.Add(listener);
        timer = new Timer { Interval = 50 };
        timer.Tick += OnTick;
        timer.Start();
    }

    internal string TraceText { get { listener.Flush(); return trace.ToString(); } }

    /// <summary>Run <paramref name="action"/> once on each newly opened form of type T.</summary>
    internal UiDriver On<T>(Action<T> action) where T : Form
    {
        formActions.Add(new KeyValuePair<Type, Action<Form>>(typeof(T), f => action((T)f)));
        return this;
    }

    private void OnTick(object sender, EventArgs e)
    {
        if (Tick != null) Tick();

        foreach (Form form in Application.OpenForms.Cast<Form>().ToList())
        {
            if (!form.Visible || handled.Contains(form)) continue;
            foreach (KeyValuePair<Type, Action<Form>> rule in formActions)
            {
                if (rule.Key.IsInstanceOfType(form))
                {
                    handled.Add(form);
                    rule.Value(form);
                    break;
                }
            }
        }

        EnumThreadWindows(threadId, (hWnd, l) =>
        {
            StringBuilder cls = new StringBuilder(64);
            GetClassName(hWnd, cls, cls.Capacity);
            if (cls.ToString() == "#32770" && IsWindowVisible(hWnd))
            {
                PostMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                ++MessageBoxesClosed;
            }
            return true;
        }, IntPtr.Zero);
    }

    /// <summary>Fails if any recorded message or trace line contains a secret encoding.</summary>
    internal void RequireNoSecretLeak(byte[] secret)
    {
        string hex = BitConverter.ToString(secret).Replace("-", "");
        string[] needles = { hex, hex.ToLowerInvariant(), Convert.ToBase64String(secret) };
        string all = string.Join("\n", Messages) + "\n" + TraceText;
        foreach (string needle in needles)
        {
            if (all.IndexOf(needle, StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException("Secret material appeared in a message or diagnostic.");
        }
    }

    public void Dispose()
    {
        timer.Stop();
        timer.Dispose();
        MessageService.MessageShowing -= onMessage;
        System.Diagnostics.Trace.Listeners.Remove(listener);
        listener.Dispose();
    }
}
