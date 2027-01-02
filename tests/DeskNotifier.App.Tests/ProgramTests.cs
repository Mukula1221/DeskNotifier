using System.Reflection;
using System.Reflection.Emit;
using DeskNotifier.App.Removal;
using Velopack;

namespace DeskNotifier.App.Tests;

public sealed class ProgramTests
{
    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(code => code.Value);

    // vpk pack 打包前會掃 Main，找不到直接呼叫 VelopackApp.Run() 就不打包。把 Run 當 delegate 傳出去也算找不到
    [Theory]
    [InlineData(@"C:\x\current\Uninstall.exe", false, true)]
    [InlineData(@"C:\x\uninstall.EXE", false, true)]
    [InlineData(@"C:\x\current\DeskNotifier.exe", false, false)]
    [InlineData(null, false, false)]
    [InlineData(@"C:\x\current\DeskNotifier.exe", true, true)]
    public void Removal_IsChosenByTheFileName_OrTheArgument(string? path, bool withArgument, bool expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.Equal(expected, RemovalProgram.IsRequested(path, withArgument ? ["--data-folder", "x", "--remove"] : ["--background"]));
        Assert.True(RemovalProgram.IsRequested(path, ["--remove-from", "x"]));
    }

    [Fact]
    public void Main_CallsVelopackAppRunDirectly()
    {
        var main = typeof(Program).GetMethod(nameof(Program.Main))!;

        Assert.Contains(CalledMethods(main), method => method.DeclaringType == typeof(VelopackApp) && method.Name == nameof(VelopackApp.Run));
    }

    private static List<MethodBase> CalledMethods(MethodInfo method)
    {
        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        var called = new List<MethodBase>();
        for (var at = 0; at < il.Length;)
        {
            var value = il[at] == 0xFE ? unchecked((short)(0xFE00 | il[at + 1])) : il[at];
            var code = OpCodesByValue[value];
            at += code.Size;
            if (code == OpCodes.Call || code == OpCodes.Callvirt) called.Add(method.Module.ResolveMethod(BitConverter.ToInt32(il, at))!);
            at += OperandSize(code, il, at);
        }

        return called;
    }

    private static int OperandSize(OpCode code, byte[] il, int at) => code.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, at)),
        _ => 4,
    };
}
