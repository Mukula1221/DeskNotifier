using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

/// <summary>
/// 一個測試自己的 plugins 資料夾。主程式要從資料夾載入插件，所以假插件也要是資料夾裡的 DLL。
/// 載入過的 DLL 在 Windows 會鎖到測試程式結束，所以放在測試的輸出資料夾，每次執行的一開始刪掉上一次留下的。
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

    /// <summary>複製一份示範插件。<paramref name="name"/> 是資料夾和主檔的名稱。</summary>
    public void AddDemoPlugin(string name = "DemoPlugin")
    {
        var source = System.IO.Path.Combine(WithDemoPlugin, "DemoPlugin");
        var target = Directory.CreateDirectory(System.IO.Path.Combine(Path, name)).FullName;
        foreach (var file in Directory.GetFiles(source))
        {
            var fileName = System.IO.Path.GetFileName(file);
            var renamed = fileName.StartsWith("DemoPlugin.", StringComparison.Ordinal) ? name + fileName["DemoPlugin".Length..] : fileName;
            File.Copy(file, System.IO.Path.Combine(target, renamed));
        }
    }

    /// <summary>
    /// 放一個插件 DLL，主程式建立它的時候呼叫 <paramref name="create"/>，之後的呼叫都轉給 <paramref name="create"/> 回傳的插件。
    /// <paramref name="create"/> 丟的例外就是插件的建構式丟的。
    /// </summary>
    public void Add(string name, Func<INotifierPlugin> create)
    {
        var key = ForwardingPlugin.Register(create);
        var folder = Directory.CreateDirectory(System.IO.Path.Combine(Path, name)).FullName;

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

    public Task RunAsync(IPluginContext context, CancellationToken ct) => _target.RunAsync(context, ct);

    internal static string Register(Func<INotifierPlugin> create)
    {
        var key = Guid.NewGuid().ToString("N");
        Targets[key] = create;
        return key;
    }
}
