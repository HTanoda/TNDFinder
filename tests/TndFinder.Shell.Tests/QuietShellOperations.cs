using System.Runtime.CompilerServices;

namespace TndFinder.Shell.Tests;

/// <summary>
/// このテストのアセンブリの全部の <see cref="ShellFileOps"/> の操作を、窓を出さないフラグつきで走らせる (利用者が同じ PC で作業しているため)。
/// アセンブリの読み込みの時に 1 回だけ立てる: 静的な値なので、テストごとに立てたり下ろしたりすると、並んで走るテストの間で食い違う。
/// </summary>
internal static class QuietShellOperations
{
    [ModuleInitializer]
    internal static void Init() => ShellFileOps.QuietForTests = true;
}
