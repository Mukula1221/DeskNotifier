using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

[assembly: AssemblyFixture(typeof(DeskNotifier.Core.Tests.PluginRunsCleanup))]

namespace DeskNotifier.Core.Tests;

/// <summary>所有測試做完時，刪掉 <see cref="PluginFolder"/> 建的資料夾，不留到下一次執行。</summary>
public sealed class PluginRunsCleanup : IDisposable
{
    public void Dispose() => PluginFolder.DeleteWhatCanBeDeleted();
}

/// <summary>
/// 一個測試自己的 plugins 資料夾。主程式要從資料夾載入插件，所以假插件也要是資料夾裡的 DLL。
/// 載入過的 DLL 在 Windows 會鎖到測試程式結束，所以放在測試的輸出資料夾，測試程式結束時刪掉，刪不掉的在下一次執行的一開始刪。
/// </summary>
internal sealed class PluginFolder
{
    private static readonly Lazy<string> Root = new(CreateRoot);
    private static int _count;

    public PluginFolder() =>
        Path = Directory.CreateDirectory(System.IO.Path.Combine(Root.Value, Interlocked.Increment(ref _count).ToString())).FullName;

    /// <summary>編譯測試專案時，從 DemoPlugin 複製過來的 plugins 資料夾，裡面只有示範插件。</summary>
    public static string WithDemoPlugin => System.IO.Path.Combine(AppContext.BaseDirectory, "plugins");

    /// <summary>交給 PluginManager.LoadAll 的資料夾。</summary>
    public string Path { get; }

    /// <summary>
    /// 把資料夾裡的每個子資料夾當成手動放的插件，交給 <c>PluginManager.LoadAll</c>，像 <c>PluginInstaller.Prepare</c> 第一次看到它們。
    /// 依資料夾名稱 Ordinal 排序，開頭是 . 的不算。
    /// </summary>
    public static IReadOnlyList<Plugins.Packages.PluginCandidate> Candidates(string pluginsFolder) =>
    [
        .. Directory.GetDirectories(pluginsFolder)
            .Select(System.IO.Path.GetFileName)
            .OfType<string>()
            .Where(name => !name.StartsWith('.'))
            .Order(StringComparer.Ordinal)
            .Select(name => new Plugins.Packages.PluginCandidate(
                new Plugins.Packages.PluginFolder(System.IO.Path.Combine(pluginsFolder, name), name), null, null, name, null, null)),
    ];

    /// <summary>複製一份示範插件。<paramref name="name"/> 是主檔的名稱，<paramref name="folder"/> 是資料夾名稱，沒有給的話和主檔一樣。</summary>
    public void AddDemoPlugin(string name = "DemoPlugin", string? folder = null)
    {
        var source = System.IO.Path.Combine(WithDemoPlugin, "DemoPlugin");
        var target = Directory.CreateDirectory(System.IO.Path.Combine(Path, folder ?? name)).FullName;
        foreach (var file in Directory.GetFiles(source))
        {
            var fileName = System.IO.Path.GetFileName(file);
            var renamed = fileName.StartsWith("DemoPlugin.", StringComparison.Ordinal) ? name + fileName["DemoPlugin".Length..] : fileName;
            File.Copy(file, System.IO.Path.Combine(target, renamed));
        }
    }

    /// <summary>
    /// 放一個插件 DLL，主程式建立它的時候呼叫 <paramref name="create"/>，之後的呼叫都轉給 <paramref name="create"/> 回傳的插件。
    /// <paramref name="create"/> 丟的例外就是插件的建構式丟的。<paramref name="name"/> 是主檔的名稱，<paramref name="folder"/> 是資料夾名稱，沒有給的話和主檔一樣。
    /// </summary>
    public void Add(string name, Func<INotifierPlugin> create, string? folder = null)
    {
        var key = ForwardingPlugin.Register(create);
        folder = Directory.CreateDirectory(System.IO.Path.Combine(Path, folder ?? name)).FullName;

        // 產生 public sealed class {name}.Plugin : ForwardingPlugin { public Plugin() : base(key) { } }
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        var type = assembly.DefineDynamicModule(name).DefineType(
            $"{name}.Plugin", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class, typeof(ForwardingPlugin));
        var il = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes).GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldstr, key);
        il.Emit(OpCodes.Call, typeof(ForwardingPlugin).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!);
        il.Emit(OpCodes.Ret);
        type.CreateType();
        assembly.Save(System.IO.Path.Combine(folder, name + ".dll"));
    }

    private static string CreateRoot()
    {
        var root = System.IO.Path.Combine(AppContext.BaseDirectory, "PluginRuns");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        return root;
    }

    /// <summary>所有測試做完時，由 <see cref="PluginRunsCleanup"/> 呼叫。還被鎖住的 DLL 刪不掉，留給下一次執行一開始刪。</summary>
    internal static void DeleteWhatCanBeDeleted()
    {
        if (!Root.IsValueCreated) return;
        var root = Root.Value;
        if (!Directory.Exists(root)) return;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            TryDelete(() => File.Delete(file));
        }

        // 從最深的資料夾刪起，裡面還有東西的會刪不掉
        foreach (var folder in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(f => f.Length).Append(root))
        {
            TryDelete(() => Directory.Delete(folder));
        }

        static void TryDelete(Action delete)
        {
            try
            {
                delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 刪不掉的下一次執行一開始會刪
            }
        }
    }
}

/// <summary>
/// 從資料夾載入的假插件。主程式只認得資料夾裡的 DLL，所以 <see cref="PluginFolder.Add"/> 產生一個繼承這個類別的 DLL，
/// 實際的工作交給測試準備的插件。要是 public，別的組件才能繼承。
/// </summary>
public abstract class ForwardingPlugin : INotifierPlugin
{
    private static readonly ConcurrentDictionary<string, Func<INotifierPlugin>> Targets = new();

    private readonly INotifierPlugin _target;

    protected ForwardingPlugin(string key) => _target = Targets[key]();

    public PluginInfo Info => _target.Info;

    public IReadOnlyList<SettingField> Fields => _target.Fields;

    public Task TestConnectionAsync(FieldValues values, CancellationToken ct) => _target.TestConnectionAsync(values, ct);

    public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) =>
        _target.LoadChoicesAsync(fieldKey, values, ct);

    public Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct) =>
        _target.LoadFileAsync(reference, values, destination, ct);

    public Task RunAsync(IPluginContext context, CancellationToken ct) => _target.RunAsync(context, ct);

    internal static string Register(Func<INotifierPlugin> create)
    {
        var key = Guid.NewGuid().ToString("N");
        Targets[key] = create;
        return key;
    }
}
