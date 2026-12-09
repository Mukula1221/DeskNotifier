using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace DeskNotifier.SandboxProbe;

internal enum Isolation
{
    /// <summary>一般程式，跟主程式一樣的權限，用來對照。</summary>
    None,
    AppContainer,
    /// <summary>權限更少的 AppContainer，連「所有應用程式套件」能讀的檔案都讀不到。</summary>
    Lpac,
}

internal static class Capability
{
    public static readonly SecurityIdentifier InternetClient = new("S-1-15-3-1");
    public static readonly SecurityIdentifier PrivateNetwork = new("S-1-15-3-3");
}

internal sealed record JobLimits(uint ActiveProcesses, ulong? MemoryBytes);

/// <summary>開出來的子程式結果。沒開起來時 <see cref="StartError"/> 是 Win32 錯誤代碼。</summary>
internal sealed record Outcome(bool Started, int Code, int StartError = 0);

/// <summary>測試用的 AppContainer，和在裡面開程式的方法。Dispose 時把 AppContainer 刪掉。</summary>
internal sealed class SandboxLauncher : IDisposable
{
    private readonly string _profileName;
    private readonly string _exe;
    private readonly string _folder;

    private SandboxLauncher(string profileName, SecurityIdentifier sid, string exe)
    {
        _profileName = profileName;
        Sid = sid;
        _exe = exe;
        _folder = Path.GetDirectoryName(exe)!;
    }

    public SecurityIdentifier Sid { get; }

    /// <summary>建立 AppContainer。之前沒刪乾淨的同名紀錄會先刪掉再建。失敗時丟出帶 HRESULT 的例外。</summary>
    public static SandboxLauncher Create(string profileName, string exe)
    {
        var hr = Native.CreateAppContainerProfile(profileName, "Desk Notifier sandbox probe", "Desk Notifier 沙箱實驗，跑完會刪掉", IntPtr.Zero, 0, out var sid);
        if (hr == Native.AlreadyExistsHResult)
        {
            Native.DeleteAppContainerProfile(profileName);
            hr = Native.CreateAppContainerProfile(profileName, "Desk Notifier sandbox probe", "Desk Notifier 沙箱實驗，跑完會刪掉", IntPtr.Zero, 0, out sid);
        }
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            return new SandboxLauncher(profileName, new SecurityIdentifier(sid), exe);
        }
        finally
        {
            Native.FreeSid(sid);
        }
    }

    /// <summary>Windows 給這個 AppContainer 的專用資料夾，裡面的程式寫得進去。</summary>
    public string OwnFolder()
    {
        Marshal.ThrowExceptionForHR(Native.GetAppContainerFolderPath(Sid.Value, out var path));
        try
        {
            return Marshal.PtrToStringUni(path)!;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    public Outcome Run(Isolation isolation, string arguments, SecurityIdentifier[]? capabilities = null, JobLimits? limits = null, int timeoutSeconds = 30)
    {
        using var child = Start(isolation, arguments, capabilities, limits);
        return child.Outcome ?? child.Wait(TimeSpan.FromSeconds(timeoutSeconds));
    }

    public Child Start(Isolation isolation, string arguments, SecurityIdentifier[]? capabilities = null, JobLimits? limits = null)
    {
        var pinned = new List<GCHandle>();
        var allocated = new List<IntPtr>();
        var list = IntPtr.Zero;
        try
        {
            var startup = new Native.StartupInfoEx { Cb = Marshal.SizeOf<Native.StartupInfoEx>() };
            if (isolation != Isolation.None)
            {
                list = AttributeList(isolation, capabilities ?? [], pinned, allocated);
                startup.AttributeList = list;
            }

            var flags = Native.CreateSuspended | Native.CreateNoWindow | (list != IntPtr.Zero ? Native.ExtendedStartupInfoPresent : 0);
            var commandLine = new StringBuilder($"\"{_exe}\" --check {arguments}");
            if (!Native.CreateProcessW(_exe, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, _folder, ref startup, out var info))
                return Child.NotStarted(Marshal.GetLastWin32Error());

            var job = IntPtr.Zero;
            if (limits is not null)
            {
                job = CreateJob(limits);
                if (!Native.AssignProcessToJobObject(job, info.Process))
                {
                    var error = Marshal.GetLastWin32Error();
                    Native.TerminateProcess(info.Process, 1);
                    Native.CloseHandle(info.Thread);
                    Native.CloseHandle(info.Process);
                    Native.CloseHandle(job);
                    return Child.NotStarted(error);
                }
            }
            Native.ResumeThread(info.Thread);
            Native.CloseHandle(info.Thread);
            return new Child(info.Process, job);
        }
        finally
        {
            if (list != IntPtr.Zero)
            {
                Native.DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(list);
            }
            foreach (var handle in pinned) handle.Free();
            foreach (var memory in allocated) Marshal.FreeHGlobal(memory);
        }
    }

    private IntPtr AttributeList(Isolation isolation, SecurityIdentifier[] capabilities, List<GCHandle> pinned, List<IntPtr> allocated)
    {
        var count = isolation == Isolation.Lpac ? 2 : 1;
        var size = IntPtr.Zero;
        Native.InitializeProcThreadAttributeList(IntPtr.Zero, count, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        if (!Native.InitializeProcThreadAttributeList(list, count, 0, ref size))
        {
            Marshal.FreeHGlobal(list);
            throw new InvalidOperationException($"InitializeProcThreadAttributeList 失敗：{Marshal.GetLastWin32Error()}");
        }

        var containerSid = Pin(BinaryForm(Sid), pinned);
        var entries = capabilities
            .Select(c => new Native.SidAndAttributes { Sid = Pin(BinaryForm(c), pinned), Attributes = Native.SeGroupEnabled })
            .ToArray();
        var security = new Native.SecurityCapabilities
        {
            AppContainerSid = containerSid,
            Capabilities = entries.Length == 0 ? IntPtr.Zero : Pin(entries, pinned),
            CapabilityCount = (uint)entries.Length,
        };
        var securityMemory = Marshal.AllocHGlobal(Marshal.SizeOf<Native.SecurityCapabilities>());
        allocated.Add(securityMemory);
        Marshal.StructureToPtr(security, securityMemory, false);
        Update(list, Native.SecurityCapabilitiesAttribute, securityMemory, Marshal.SizeOf<Native.SecurityCapabilities>());

        if (isolation == Isolation.Lpac)
        {
            var policy = Marshal.AllocHGlobal(sizeof(int));
            allocated.Add(policy);
            Marshal.WriteInt32(policy, 1); // PROCESS_CREATION_ALL_APPLICATION_PACKAGES_OPT_OUT
            Update(list, Native.AllApplicationPackagesPolicyAttribute, policy, sizeof(int));
        }
        return list;
    }

    private static void Update(IntPtr list, IntPtr attribute, IntPtr value, int size)
    {
        if (!Native.UpdateProcThreadAttribute(list, 0, attribute, value, size, IntPtr.Zero, IntPtr.Zero))
            throw new InvalidOperationException($"UpdateProcThreadAttribute 失敗：{Marshal.GetLastWin32Error()}");
    }

    private static byte[] BinaryForm(SecurityIdentifier sid)
    {
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        return bytes;
    }

    private static IntPtr Pin(object value, List<GCHandle> pinned)
    {
        var handle = GCHandle.Alloc(value, GCHandleType.Pinned);
        pinned.Add(handle);
        return handle.AddrOfPinnedObject();
    }

    private static IntPtr CreateJob(JobLimits limits)
    {
        var job = Native.CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new InvalidOperationException($"CreateJobObject 失敗：{Marshal.GetLastWin32Error()}");
        var info = new Native.JobExtendedLimit();
        info.Basic.LimitFlags = Native.JobKillOnClose | Native.JobActiveProcess | Native.JobDieOnUnhandledException;
        info.Basic.ActiveProcessLimit = limits.ActiveProcesses;
        if (limits.MemoryBytes is { } bytes)
        {
            info.Basic.LimitFlags |= Native.JobProcessMemory;
            info.ProcessMemoryLimit = (UIntPtr)bytes;
        }
        if (!Native.SetInformationJobObject(job, Native.JobExtendedLimitInformationClass, ref info, Marshal.SizeOf<Native.JobExtendedLimit>()))
        {
            var error = Marshal.GetLastWin32Error();
            Native.CloseHandle(job);
            throw new InvalidOperationException($"SetInformationJobObject 失敗：{error}");
        }
        return job;
    }

    public void Dispose() => Native.DeleteAppContainerProfile(_profileName);

    internal sealed class Child : IDisposable
    {
        private IntPtr _process;
        private IntPtr _job;

        public Child(IntPtr process, IntPtr job)
        {
            _process = process;
            _job = job;
        }

        private Child(Outcome outcome) => Outcome = outcome;

        public static Child NotStarted(int error) => new(new Outcome(false, 0, error));

        /// <summary>沒開起來的話是結果，開起來的是 null。</summary>
        public Outcome? Outcome { get; }

        public Outcome Wait(TimeSpan timeout)
        {
            if (Outcome is not null) return Outcome;
            if (Native.WaitForSingleObject(_process, (uint)timeout.TotalMilliseconds) == Native.WaitTimeout)
            {
                Native.TerminateProcess(_process, 1);
                return new Outcome(true, ChildChecks.TimedOut);
            }
            Native.GetExitCodeProcess(_process, out var code);
            return new Outcome(true, unchecked((int)code));
        }

        /// <summary>關掉 job。job 設了「關掉時結束裡面的程式」，所以子程式應該跟著結束。</summary>
        public void CloseJob()
        {
            if (_job == IntPtr.Zero) return;
            Native.CloseHandle(_job);
            _job = IntPtr.Zero;
        }

        public bool HasExitedWithin(TimeSpan timeout) =>
            Outcome is not null || Native.WaitForSingleObject(_process, (uint)timeout.TotalMilliseconds) != Native.WaitTimeout;

        public void Dispose()
        {
            if (_process != IntPtr.Zero)
            {
                if (Native.WaitForSingleObject(_process, 0) == Native.WaitTimeout) Native.TerminateProcess(_process, 1);
                Native.CloseHandle(_process);
                _process = IntPtr.Zero;
            }
            CloseJob();
        }
    }
}
