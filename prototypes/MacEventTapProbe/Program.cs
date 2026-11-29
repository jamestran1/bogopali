// PROTOTYPE, throwaway (wayfinder ticket #35). No tests, minimal error handling.
// One binary, two bundles: Contents/Resources/mode.txt says "active" or "listen".
//   active: kCGEventTapOptionDefault, swallows by returning NULL.
//   listen: kCGEventTapOptionListenOnly, emulates swallowing by erasing one extra character.
// Logs everything to <container>/Library/Application Support/probe.log.
// Quit: Control + Option + Q.

using System.Runtime.InteropServices;
using Bogopali.Core;

internal static unsafe class Program
{
    private const long InjectedTag = 0x50414C49; // "PALI"
    private const ushort KeyGrave = 50, KeyQ = 12, KeyBackspace = 51;
    private const ulong FlagShift = 0x20000, FlagControl = 0x40000, FlagOption = 0x80000, FlagCommand = 0x100000;

    private static string s_mode = "listen";
    private static bool Active => s_mode == "active";
    private static TranslationSession s_session = null!;
    private static nint s_tap;
    private static nint s_source;
    private static bool s_quit;
    private static readonly HashSet<long> s_swallowedKeyUps = [];
    private static StreamWriter s_log = null!;

    private static int Main()
    {
        string resources = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "mode.txt"));
        if (File.Exists(resources))
        {
            s_mode = File.ReadAllText(resources).Trim();
        }

        string dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Directory.CreateDirectory(dir);
        string logPath = Path.Combine(dir, "probe.log");
        s_log = new StreamWriter(logPath, append: true) { AutoFlush = true };

        Log("==================================================");
        Log($"start  mode={s_mode}  pid={Environment.ProcessId}  macOS={Environment.OSVersion.Version}");
        string? container = Environment.GetEnvironmentVariable("APP_SANDBOX_CONTAINER_ID");
        Log("sandboxed=" + (container is null ? "NO" : $"yes ({container})"));
        Log($"log={logPath}");
        LogPermissions("preflight before request");

        Log($"CGRequestListenEventAccess() -> {Native.CGRequestListenEventAccess() != 0}");
        Log($"CGRequestPostEventAccess()   -> {Native.CGRequestPostEventAccess() != 0}");
        LogPermissions("preflight after request");

        InputEngine engine = new(TelexRuleSet.Default, TimeProvider.System);
        s_session = new TranslationSession(engine, new MacKeystrokeSender(Active));
        s_session.ModeChanged += (_, m) => Log($"MODE -> {m}");

        nint defaultMode = Native.CFString("kCFRunLoopDefaultMode");
        int attempt = 0;
        while (!s_quit)
        {
            if (s_tap == 0)
            {
                TryCreateTap(++attempt, defaultMode);
            }

            Native.CFRunLoopRunInMode(defaultMode, 1.0, 0);
        }

        Log("quit");
        return 0;
    }

    private static void TryCreateTap(int attempt, nint mode)
    {
        ulong mask = (1UL << 10) | (1UL << 11) | (1UL << 12) | (1UL << 1) | (1UL << 3) | (1UL << 25);
        uint options = Active ? 0u : 1u;
        s_tap = Native.CGEventTapCreate(1 /* session */, 0 /* head */, options, mask, &TapCallback, null);
        if (s_tap == 0)
        {
            if (attempt == 1 || attempt % 10 == 0)
            {
                Log($"CGEventTapCreate({(Active ? "Default/active" : "ListenOnly")}) FAILED (attempt {attempt}); retrying every 1s");
                LogPermissions("preflight while failing");
            }

            return;
        }

        s_source = Native.CFMachPortCreateRunLoopSource(0, s_tap, 0);
        Native.CFRunLoopAddSource(Native.CFRunLoopGetCurrent(), s_source, mode);
        Native.CGEventTapEnable(s_tap, 1);
        Log($"CGEventTapCreate({(Active ? "Default/active" : "ListenOnly")}) OK on attempt {attempt}");
        LogPermissions("preflight after tap created");
        Log("Type now. Toggle = Option+`  Quit = Control+Option+Q");
    }

    private static void LogPermissions(string when) =>
        Log($"[{when}] ListenEvent={Native.CGPreflightListenEventAccess() != 0} PostEvent={Native.CGPreflightPostEventAccess() != 0} AXIsProcessTrusted={Native.AXIsProcessTrusted() != 0}");

    [UnmanagedCallersOnly]
    private static nint TapCallback(nint proxy, uint type, nint ev, void* user)
    {
        try
        {
            return Handle(type, ev);
        }
        catch (Exception ex)
        {
            Log("callback exception: " + ex);
            return ev;
        }
    }

    private static nint Handle(uint type, nint ev)
    {
        if (type is 0xFFFFFFFE or 0xFFFFFFFF)
        {
            Log($"tap disabled by {(type == 0xFFFFFFFE ? "TIMEOUT" : "USER INPUT")}; re-enabling");
            Native.CGEventTapEnable(s_tap, 1);
            return ev;
        }

        if (type is 1 or 3 or 25)
        {
            s_session.Handle(InputEvent.MouseClick);
            Log("mouse down");
            return ev;
        }

        long userData = Native.CGEventGetIntegerValueField(ev, 42 /* kCGEventSourceUserData */);
        long keycode = Native.CGEventGetIntegerValueField(ev, 9 /* kCGKeyboardEventKeycode */);
        ulong flags = Native.CGEventGetFlags(ev);
        string chars = UnicodeOf(ev);

        if (type == 12)
        {
            return ev; // flagsChanged: ignore
        }

        if (userData == InjectedTag)
        {
            Log($"  own injected event came back: type={type} key={keycode} chars={Show(chars)} (tag recognised)");
            return ev;
        }

        if (type == 11)
        {
            if (Active && s_swallowedKeyUps.Remove(keycode))
            {
                return 0;
            }

            return ev;
        }

        // keyDown
        bool option = (flags & FlagOption) != 0, control = (flags & FlagControl) != 0, command = (flags & FlagCommand) != 0;

        if (keycode == KeyQ && option && control)
        {
            Log("quit hotkey");
            s_quit = true;
            Native.CFRunLoopStop(Native.CFRunLoopGetCurrent());
            return Swallowed(keycode, ev, "quit");
        }

        InputEvent input = Classify(keycode, chars, option, control, command);
        if (keycode == KeyGrave && option && !control && !command)
        {
            input = InputEvent.ToggleHotkey;
        }

        KeyDecision decision = s_session.Handle(input);
        string what = input.Kind == InputEventKind.Character ? $"'{input.Character}'" : input.Kind.ToString();
        Log($"key={keycode,3} flags=0x{flags:x} chars={Show(chars),-10} -> {what,-18} decision={decision.Action}{(decision.Action == KeyAction.Replace ? $"(erase {decision.EraseCount}, \"{decision.Text}\")" : "")} mode={s_session.Mode}");

        return decision.Action == KeyAction.PassThrough ? ev : Swallowed(keycode, ev, decision.Action.ToString());
    }

    private static nint Swallowed(long keycode, nint ev, string why)
    {
        if (Active)
        {
            s_swallowedKeyUps.Add(keycode);
            return 0;
        }

        Log($"  (listen-only: cannot swallow {why}; trigger reaches the app)");
        return ev;
    }

    private static InputEvent Classify(long keycode, string chars, bool option, bool control, bool command)
    {
        switch (keycode)
        {
            case 123 or 124 or 125 or 126 or 115 or 119 or 116 or 121:
                return InputEvent.NavigationKey;
            case 36 or 76 or 48 or 53 or 51 or 117:
                return InputEvent.EditingKey;
        }

        if (option || control || command)
        {
            return InputEvent.ModifiedKeystroke;
        }

        return chars.Length == 1 && chars[0] >= 0x20 ? InputEvent.Typed(chars[0]) : InputEvent.EditingKey;
    }

    private static string UnicodeOf(nint ev)
    {
        ushort* buf = stackalloc ushort[8];
        Native.CGEventKeyboardGetUnicodeString(ev, 8, out nuint len, buf);
        return new string((char*)buf, 0, (int)len);
    }

    private static string Show(string s) =>
        s.Length == 0 ? "<none>" : string.Join(" ", s.Select(c => c >= 0x20 ? $"{c}" : $"U+{(int)c:X4}"));

    internal static void Log(string line)
    {
        string text = $"{DateTime.Now:HH:mm:ss.fff} {line}";
        s_log.WriteLine(text);
        Console.Error.WriteLine(text);
    }

    private sealed class MacKeystrokeSender(bool active) : IKeystrokeSender
    {
        private readonly nint _source = CreateSource();

        private static nint CreateSource()
        {
            nint src = Native.CGEventSourceCreate(-1 /* private */);
            Native.CGEventSourceSetUserData(src, InjectedTag);
            return src;
        }

        public void Send(int eraseCount, string text)
        {
            // Listen-only: the trigger key already reached the app, so erase it too.
            int erase = active ? eraseCount : eraseCount + 1;
            Log($"  send: {erase} Backspace(s) + \"{text}\"{(active ? "" : " (one extra Backspace for the leaked trigger)")}");
            for (int i = 0; i < erase; i++)
            {
                Post(KeyBackspace, null);
            }

            Post(0, text);
        }

        private void Post(ushort keycode, string? text)
        {
            foreach (byte down in new byte[] { 1, 0 })
            {
                nint e = Native.CGEventCreateKeyboardEvent(_source, keycode, down);
                Native.CGEventSetFlags(e, 0);
                if (text is not null)
                {
                    fixed (char* p = text)
                    {
                        Native.CGEventKeyboardSetUnicodeString(e, (nuint)text.Length, (ushort*)p);
                    }
                }

                Native.CGEventPost(0 /* HID */, e);
                Native.CFRelease(e);
            }
        }
    }
}

internal static unsafe class Native
{
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string AS = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

    public static nint CFString(string exportName) =>
        *(nint*)NativeLibrary.GetExport(NativeLibrary.Load(CF), exportName);

    [DllImport(CG)] public static extern byte CGPreflightListenEventAccess();
    [DllImport(CG)] public static extern byte CGRequestListenEventAccess();
    [DllImport(CG)] public static extern byte CGPreflightPostEventAccess();
    [DllImport(CG)] public static extern byte CGRequestPostEventAccess();
    [DllImport(AS)] public static extern byte AXIsProcessTrusted();

    [DllImport(CG)]
    public static extern nint CGEventTapCreate(uint tap, uint place, uint options, ulong mask,
        delegate* unmanaged<nint, uint, nint, void*, nint> callback, void* userInfo);

    [DllImport(CG)] public static extern void CGEventTapEnable(nint tap, byte enable);
    [DllImport(CG)] public static extern long CGEventGetIntegerValueField(nint ev, uint field);
    [DllImport(CG)] public static extern ulong CGEventGetFlags(nint ev);
    [DllImport(CG)] public static extern void CGEventSetFlags(nint ev, ulong flags);
    [DllImport(CG)] public static extern void CGEventKeyboardGetUnicodeString(nint ev, nuint max, out nuint actual, ushort* buf);
    [DllImport(CG)] public static extern void CGEventKeyboardSetUnicodeString(nint ev, nuint len, ushort* str);
    [DllImport(CG)] public static extern nint CGEventSourceCreate(int stateId);
    [DllImport(CG)] public static extern void CGEventSourceSetUserData(nint src, long data);
    [DllImport(CG)] public static extern nint CGEventCreateKeyboardEvent(nint src, ushort keycode, byte down);
    [DllImport(CG)] public static extern void CGEventPost(uint tap, nint ev);

    [DllImport(CF)] public static extern nint CFMachPortCreateRunLoopSource(nint alloc, nint port, nint order);
    [DllImport(CF)] public static extern nint CFRunLoopGetCurrent();
    [DllImport(CF)] public static extern void CFRunLoopAddSource(nint rl, nint source, nint mode);
    [DllImport(CF)] public static extern int CFRunLoopRunInMode(nint mode, double seconds, byte returnAfterSourceHandled);
    [DllImport(CF)] public static extern void CFRunLoopStop(nint rl);
    [DllImport(CF)] public static extern void CFRelease(nint obj);
}
