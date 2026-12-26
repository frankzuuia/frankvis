using System.Diagnostics;
using System.Runtime.InteropServices;
using Itachi.Core.Guardian;
using Microsoft.Win32;

namespace Itachi.Hands;

/// <summary>Observe only new display events for the package and player selected by an installed shortcut.</summary>
internal sealed class EmulatorLaunch(StreamReader reader, string instance, string package, string player) : IDisposable
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")]
    static extern nint LocalFree(nint memory);

    static string[] Arguments(string args)
    {
        var ptr = CommandLineToArgvW("player " + args, out var count);
        if (ptr == 0) return [];
        try
        {
            return Enumerable.Range(0, count).Select(i =>
                Marshal.PtrToStringUni(Marshal.ReadIntPtr(ptr, i * IntPtr.Size)) ?? "").ToArray();
        }
        finally { LocalFree(ptr); }
    }

    internal static EmulatorLaunch? Observe(string link)
    {
        object? shell = null, shortcut = null;
        try
        {
            if (System.Type.GetTypeFromProgID("WScript.Shell") is not { } type) return null;
            shell = Activator.CreateInstance(type);
            shortcut = ((dynamic)shell!).CreateShortcut(link);
            string player = ((dynamic)shortcut).TargetPath;
            var args = Arguments((string)((dynamic)shortcut).Arguments);
            string? Value(string key) => Array.IndexOf(args, key) is var i && i > 0 ? args.ElementAtOrDefault(i + 1) : null;
            if (Value("--instance") is not { Length: > 0 } instance || Value("--package") is not { Length: > 0 } package) return null;
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\BlueStacks_nxt");
            if (key?.GetValue("InstallDir") is not string install || key.GetValue("LogDir") is not string log ||
                !string.Equals(Path.Combine(install, "HD-Player.exe"), player, StringComparison.OrdinalIgnoreCase)) return null;
            var stream = new FileStream(Path.Combine(log, "Player.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                stream.Seek(0, SeekOrigin.End);
                return new(new StreamReader(stream), instance, package, player);
            }
            catch { stream.Dispose(); throw; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or ArgumentException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or System.Security.SecurityException)
        { return null; }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }

    internal async Task<Outcome> Wait(string name, CancellationToken c)
    {
        var watch = Stopwatch.StartNew();
        uint? displayed = null;
        try
        {
            while (watch.Elapsed < TimeSpan.FromMinutes(1))
            {
                c.ThrowIfCancellationRequested();
                while (await reader.ReadLineAsync(c) is { } line)
                {
                    const string marker = "hcallOnActivityDisplayedClbk : package = ";
                    var pos = line.IndexOf(marker, StringComparison.Ordinal);
                    if (pos < 0) continue;
                    var header = line[..pos].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (header.Length < 6 || header[5] != instance || !uint.TryParse(header[2], out var pid)) continue;
                    displayed = line.AsSpan(pos + marker.Length).StartsWith(package + " ", StringComparison.Ordinal) ? pid : null;
                }
                if (displayed is { } id && Desk.All().FirstOrDefault(w => w.Pid == id &&
                    player.Equals(w.Path, StringComparison.OrdinalIgnoreCase)) is { } window)
                {
                    var front = Desk.Front()?.Handle == window.Handle;
                    return new(true, front ? $"{name} está al frente." : $"{name} está abierto en segundo plano.", true,
                        new { window.Pid, front, ms = watch.ElapsedMilliseconds });
                }
                await Task.Delay(250, c);
            }
        }
        catch (IOException) { /* The player may rotate its log during startup. Do not repeat the launch. */ }
        return new(true, $"Pedí abrir {name} en BlueStacks, pero no pude confirmar la carga.", false);
    }

    public void Dispose() => reader.Dispose();
}
