using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using FFSTrainer.Game;

namespace FFSTrainer;

/// <summary>Numeric keypad shortcuts, registered only while the game is in the foreground.</summary>
public sealed partial class HotKeys : IDisposable
{
    const int WmHotKey = 0x312;
    const uint NoRepeat = 0x4000;

    public static readonly (Cheat Cheat, uint Key, string Label)[] Map =
    [
        (Cheat.Money, 0x61, "Num 1"), (Cheat.Popularity, 0x62, "Num 2"), (Cheat.Stock, 0x63, "Num 3"),
        (Cheat.InstantCook, 0x64, "Num 4"), (Cheat.NoBurn, 0x65, "Num 5"), (Cheat.Patience, 0x66, "Num 6"),
        (Cheat.Xp, 0x67, "Num 7"), (Cheat.FreeShop, 0x68, "Num 8"), (Cheat.Syrup, 0x69, "Num 9"),
        (Cheat.Temperature, 0x60, "Num 0"), (Cheat.PerfectOrders, 0x6B, "Num +"), (Cheat.Clean, 0x6D, "Num -"),
        (Cheat.CleanOil, 0x6A, "Num *"),
    ];

    readonly nint window;
    readonly HwndSource source;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Action<Cheat> pressed;
    bool registered;

    public HotKeys(nint window, Action<Cheat> pressed)
    {
        this.window = window;
        this.pressed = pressed;
        source = HwndSource.FromHwnd(window);
        source.AddHook(Hook);
        timer.Tick += (_, _) => Refresh();
        timer.Start();
    }

    void Refresh()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        var gameInFront = System.Diagnostics.Process.GetProcessesByName(GameProcess.ProcessName).Any(p => { using (p) return p.Id == pid; });
        if (gameInFront == registered) return;
        registered = gameInFront;
        foreach (var (cheat, key, label) in Map)
        {
            if (!gameInFront) UnregisterHotKey(window, (int)cheat);
            else if (!RegisterHotKey(window, (int)cheat, NoRepeat, key)) Log.Write($"Raccourci {label} déjà utilisé par une autre application");
        }
    }

    nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotKey)
        {
            pressed((Cheat)(int)wParam);
            handled = true;
        }
        return 0;
    }

    public void Dispose()
    {
        timer.Stop();
        source.RemoveHook(Hook);
        foreach (var (cheat, _, _) in Map) UnregisterHotKey(window, (int)cheat);
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint window, int id);
}
