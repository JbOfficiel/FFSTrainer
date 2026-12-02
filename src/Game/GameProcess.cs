using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FFSTrainer.Game;

/// <summary>Raw access to the game's memory.</summary>
public sealed partial class GameProcess : IDisposable
{
    public const string ProcessName = "ProjectBakery-Win64-Shipping";
    const uint QueryInformation = 0x400, VmRead = 0x10, VmWrite = 0x20, VmOperation = 0x8, SuspendResume = 0x800;

    readonly nint handle;
    readonly Process process;

    public ulong Base { get; }
    public uint Size { get; }
    public int Id => process.Id;
    public long StartTime { get; }
    public bool HasExited => process.HasExited;

    public GameProcess(Process process, bool readOnly = false)
    {
        this.process = process;
        Base = (ulong)process.MainModule!.BaseAddress;
        Size = (uint)process.MainModule.ModuleMemorySize;
        StartTime = process.StartTime.ToFileTimeUtc();
        var access = QueryInformation | VmRead | (readOnly ? 0 : VmWrite | VmOperation | SuspendResume);
        handle = OpenProcess(access, false, process.Id);
        if (handle == 0) throw new Win32Exception();
    }

    public byte[]? Read(ulong address, int length)
    {
        var buffer = new byte[length];
        return ReadProcessMemory(handle, address, buffer, length, out var read) && read == length ? buffer : null;
    }

    public ulong U64(ulong address) => Read(address, 8) is { } b ? BitConverter.ToUInt64(b) : 0;
    public uint U32(ulong address) => Read(address, 4) is { } b ? BitConverter.ToUInt32(b) : 0;

    public bool Write(ulong address, byte[] data) =>
        WriteProcessMemory(handle, address, data, data.Length, out var written) && written == data.Length;

    /// <summary>Runs an action while every game thread is stopped, so that no script executes meanwhile.</summary>
    public void WhileSuspended(Action action)
    {
        if (NtSuspendProcess(handle) != 0) throw new InvalidOperationException("Impossible de suspendre le jeu.");
        try { action(); }
        finally { NtResumeProcess(handle); }
    }

    public void Dispose()
    {
        CloseHandle(handle);
        process.Dispose();
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadProcessMemory(nint handle, ulong address, [Out] byte[] buffer, nint size, out nint read);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteProcessMemory(nint handle, ulong address, byte[] buffer, nint size, out nint written);
    [LibraryImport("ntdll.dll")]
    private static partial int NtSuspendProcess(nint handle);
    [LibraryImport("ntdll.dll")]
    private static partial int NtResumeProcess(nint handle);
}
