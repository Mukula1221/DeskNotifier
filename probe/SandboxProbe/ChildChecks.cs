using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using DeskKit.Core.Plugins;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using Microsoft.Win32;

namespace DeskNotifier.SandboxProbe;

/// <summary>
/// 被測的那一邊：每次只做一件事，用結束代碼回報。0 是做得到，其他是做不到的原因。
/// 不印任何東西，讀到的內容也不回傳，只回報做不做得到。
/// </summary>
internal static class ChildChecks
{
    public const int HttpFailed = 7001;
    public const int TimedOut = 7002;
    public const int OutOfMemory = 7003;
    public const int PluginNotLoaded = 7004;
    public const int WrongAnswer = 7005;
    public const int ChildFailed = 7006;
    public const int Unexpected = 7999;

    public static int Run(string[] args)
    {
        try
        {
            return args[1] switch
            {
                "start" => 0,
                "sleep" => Sleep(int.Parse(args[2])),
                "cred" => ReadCredential(args[2]),
                "read" => Do(() => File.ReadAllBytes(args[2])),
                "list" => Do(() => Directory.EnumerateFileSystemEntries(args[2]).Count()),
                "write" => Do(() => File.WriteAllText(args[2], "probe")),
                "reg" => WriteRegistry(args[2]),
                "mem" => OpenMemory(int.Parse(args[2])),
                "spawn" => Spawn(),
                "alloc" => Allocate(int.Parse(args[2])),
                "pipe" => Pipe(args[2]),
                "http" => Http(args[2]),
                "tcp" => Tcp(args[2], int.Parse(args[3])),
                "plugin" => LoadPlugin(args[2], args[3]),
                _ => Unexpected,
            };
        }
        catch (Exception e)
        {
            return CodeFor(e);
        }
    }

    private static int CodeFor(Exception e) => e switch
    {
        UnauthorizedAccessException => 5,
        SocketException s => s.ErrorCode,
        Win32Exception w => w.NativeErrorCode,
        HttpRequestException { InnerException: SocketException s } => s.ErrorCode,
        HttpRequestException => HttpFailed,
        OperationCanceledException or TimeoutException => TimedOut,
        OutOfMemoryException => OutOfMemory,
        IOException io when (io.HResult & 0xFFFF0000) == 0x80070000 => io.HResult & 0xFFFF,
        _ => Unexpected,
    };

    private static int Do(Action action)
    {
        action();
        return 0;
    }

    private static int Do<T>(Func<T> action)
    {
        _ = action();
        return 0;
    }

    private static int Sleep(int seconds)
    {
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        return 0;
    }

    private static int ReadCredential(string target)
    {
        if (!Native.CredReadW(target, Native.CredTypeGeneric, 0, out var credential))
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        Native.CredFree(credential);
        return 0;
    }

    private static int WriteRegistry(string subKey)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
        return key is null ? ChildFailed : 0;
    }

    private static int OpenMemory(int processId)
    {
        const uint vmRead = 0x0010, queryLimited = 0x1000;
        var handle = Native.OpenProcess(vmRead | queryLimited, false, processId);
        if (handle == IntPtr.Zero) return System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        Native.CloseHandle(handle);
        return 0;
    }

    private static int Spawn()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!, "--check start") { UseShellExecute = false, CreateNoWindow = true };
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Process.Start 回傳 null");
        if (!child.WaitForExit(TimeSpan.FromSeconds(10))) return TimedOut;
        return child.ExitCode == 0 ? 0 : ChildFailed;
    }

    private static int Allocate(int megabytes)
    {
        var kept = new List<byte[]>();
        for (var i = 0; i < megabytes / 10; i++)
        {
            var block = new byte[10 * 1024 * 1024];
            block.AsSpan().Fill(1);
            kept.Add(block);
        }
        GC.KeepAlive(kept);
        return 0;
    }

    private static int Pipe(string name)
    {
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        client.Connect(TimeSpan.FromSeconds(5));
        using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(client, leaveOpen: true);
        writer.WriteLine("ping");
        return reader.ReadLine() == "pong" ? 0 : WrongAnswer;
    }

    private static int Http(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var response = http.GetAsync(url).GetAwaiter().GetResult();
        return 0;
    }

    private static int Tcp(string host, int port)
    {
        using var client = new TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        client.ConnectAsync(host, port, timeout.Token).AsTask().GetAwaiter().GetResult();
        return 0;
    }

    private static int LoadPlugin(string folder, string mainName)
    {
        var loaded = new PluginLoader<INotifierPlugin>(typeof(FieldValues).Assembly).Load(folder, mainName);
        if (loaded.Plugin is null) return PluginNotLoaded;
        _ = loaded.Plugin.Info.Name;
        _ = loaded.Plugin.Fields.Count;
        return 0;
    }
}
