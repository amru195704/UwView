using UwView.Core.Cli;
using Xunit;

namespace UwView.Core.Tests;

/// <summary>
/// Windows で、CLI の出力をコンソールにつなぐ順番（口は偽物。本物の Windows の動きは実機で見る）。
/// 偽物の AttachToParent は、標準入出力の 3 つともコンソールの物に替える。
/// </summary>
public class CliHostTests
{
    private const int In = CliHost.StdInputHandle, Out = CliHost.StdOutputHandle, Err = CliHost.StdErrorHandle;
    private static readonly IntPtr Lost = 0, File1 = 11, File2 = 12, File3 = 13, Keyboard = 101, Attached = 102, Screen = 103;

    private sealed class Fake(IntPtr input, IntPtr output, IntPtr error) : CliHost.IConsoleWiring
    {
        private readonly Dictionary<int, IntPtr> _std = new() { [In] = input, [Out] = output, [Err] = error };
        public bool HasConsole = true, HasScreen = true;
        public int Attaches;
        public (IntPtr, IntPtr, IntPtr) Now => (_std[In], _std[Out], _std[Err]);

        public IntPtr Get(int which) => _std[which];
        public void Set(int which, IntPtr handle) => _std[which] = handle;
        public bool IsAttached(IntPtr handle) => handle != Lost;
        public bool AttachToParent()
        {
            Attaches++;
            if (!HasConsole) return false;
            (_std[In], _std[Out], _std[Err]) = (Keyboard, Attached, Attached);
            return true;
        }
        public IntPtr? OpenScreen() => HasScreen ? Screen : null;
    }

    private static Fake Run(Fake f) { CliHost.ConnectLostOutputs(f); return f; }

    [Fact]   // type app.log | uvf - 語
    public void PipedInputSurvivesWhenOutputsGoToTheScreen()
        => Assert.Equal((File1, Screen, Screen), Run(new Fake(File1, Lost, Lost)).Now);

    [Fact]   // uvf app.log 語 > out.txt
    public void RedirectedOutputSurvivesWhenErrorGoesToTheScreen()
        => Assert.Equal((Keyboard, File2, Screen), Run(new Fake(Lost, File2, Lost)).Now);

    [Fact]   // uvf app.log 語 2> err.txt
    public void RedirectedErrorSurvivesWhenOutputGoesToTheScreen()
        => Assert.Equal((Keyboard, Screen, File3), Run(new Fake(Lost, Lost, File3)).Now);

    [Fact]   // type app.log | uvf - 語 > out.txt
    public void PipedInputAndRedirectedOutputBothSurvive()
        => Assert.Equal((File1, File2, Screen), Run(new Fake(File1, File2, Lost)).Now);

    [Fact]   // uvf app.log 語
    public void EverythingGoesToTheConsoleWhenNothingIsRedirected()
        => Assert.Equal((Keyboard, Screen, Screen), Run(new Fake(Lost, Lost, Lost)).Now);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NothingChangesWhenBothOutputsAreRedirected(bool piped)
    {
        var f = Run(new Fake(piped ? File1 : Lost, File2, File3));
        Assert.Equal(0, f.Attaches);
        Assert.Equal((piped ? File1 : Lost, File2, File3), f.Now);
    }

    [Fact]   // 呼び出し元にコンソールが無い（サービスや AI のアプリから）
    public void NothingChangesWithoutAParentConsole()
        => Assert.Equal((File1, File2, Lost), Run(new Fake(File1, File2, Lost) { HasConsole = false }).Now);

    [Fact]
    public void RedirectedHandlesAreRestoredEvenIfTheScreenCannotBeOpened()
        => Assert.Equal((File1, File2, Attached), Run(new Fake(File1, File2, Lost) { HasScreen = false }).Now);
}
