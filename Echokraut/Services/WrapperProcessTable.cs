using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Echokraut.Services;

/// <summary>
/// <see cref="ISystemProcessTable"/> on Windows: Toolhelp snapshot for ids and parents, the image path per process,
/// and the command line only for uv/python (a cheap native query, no WMI).
/// </summary>
public sealed class WindowsProcessTable : ISystemProcessTable
{
    public IReadOnlyList<SystemProcess> Snapshot()
    {
        var result = new List<SystemProcess>();
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == InvalidHandle) throw new InvalidOperationException($"CreateToolhelp32Snapshot failed ({Marshal.GetLastWin32Error()})");
        try
        {
            var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32First(snapshot, ref entry)) return result;
            do
            {
                var id = (int)entry.th32ProcessID;
                var (image, start, commandLine) = Describe(id);
                result.Add(new SystemProcess(id, (int)entry.th32ParentProcessID, start, image, commandLine));
            }
            while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return result;
    }

    public void Kill(SystemProcess process)
    {
        using var p = Open(process);
        p?.Kill();
    }

    public bool WaitForExit(SystemProcess process, TimeSpan timeout)
    {
        using var p = Open(process);
        return p == null || p.WaitForExit(timeout);
    }

    /// <summary>The live process with that id, or null when it is gone or the id now names another process.</summary>
    private static Process? Open(SystemProcess process)
    {
        try
        {
            var p = Process.GetProcessById(process.Id);
            if (p.HasExited || p.StartTime.ToUniversalTime() != process.StartTime) { p.Dispose(); return null; }
            return p;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Gone, or not ours to open (access denied): nothing this sweep can end or wait for.
            return null;
        }
    }

    private static (string? Image, DateTime Start, string? CommandLine) Describe(int id)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)id);
        if (handle == IntPtr.Zero) return (null, DateTime.MinValue, null);
        try
        {
            string? image = null;
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            if (QueryFullProcessImageName(handle, 0, buffer, ref size)) image = buffer.ToString();

            var start = GetProcessTimes(handle, out var created, out _, out _, out _)
                ? DateTime.FromFileTimeUtc(created)
                : DateTime.MinValue;

            var commandLine = WrapperProcessSweeper.IsInterpreter(image) ? CommandLine(handle) : null;
            return (image, start, commandLine);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string? CommandLine(IntPtr handle)
    {
        // ProcessCommandLineInformation answers a UNICODE_STRING followed by its buffer (Windows 8.1+).
        var length = 0;
        NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, ref length);
        if (length <= 0) return null;
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, length, ref length) != 0) return null;
            var text = Marshal.PtrToStructure<UnicodeString>(buffer);
            return text.Buffer == IntPtr.Zero ? null : Marshal.PtrToStringUni(text.Buffer, text.Length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private const uint Th32csSnapProcess = 0x2;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, ref int returnLength);
}
