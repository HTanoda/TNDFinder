using System.Windows;
using System.Windows.Input;

namespace UiShots.Scenes;

/// <summary>
/// Task 5 修正 T2: 場面の始めと終わりで、ハーネスの窓のキーボード フォーカス (<see cref="Keyboard.FocusedElement"/>) と、窓の論理フォーカス
/// (<see cref="FocusManager.GetFocusedElement(DependencyObject)"/>) が変わっていないことを主張する。製品の本物の <c>Focus()</c> /
/// <c>Keyboard.Focus()</c> / 論理フォーカスの設定に、どの差し込み口も通らずに届く道があれば、どちらかが変わって落ちる。
/// </summary>
internal sealed class FocusGuard
{
    /// <summary>場面を包んで、始めと終わりでフォーカスが変わっていないことを主張する (Task 5 で足した場面に付ける)。</summary>
    internal sealed class Guarded(IScene inner) : IScene
    {
        public string Name => inner.Name;

        public void Run(SceneContext context)
        {
            var guard = new FocusGuard(context.Window);
            try
            {
                inner.Run(context);
            }
            finally
            {
                guard.Check(inner.Name);
            }
        }
    }

    private readonly Window _window;
    private readonly IInputElement? _keyboard;
    private readonly IInputElement? _logical;

    public FocusGuard(Window window)
    {
        _window = window;
        _keyboard = Keyboard.FocusedElement;
        _logical = FocusManager.GetFocusedElement(window);
    }

    public void Check(string scene)
    {
        Ui.Pump();
        var keyboard = Keyboard.FocusedElement;
        var logical = FocusManager.GetFocusedElement(_window);
        Isolation.Check(ReferenceEquals(keyboard, _keyboard) && ReferenceEquals(logical, _logical),
            $"{scene}: 場面の間に本物のフォーカスは動いていない (キーボード {Describe(_keyboard)} → {Describe(keyboard)}、窓の論理フォーカス {Describe(_logical)} → {Describe(logical)})");
    }

    private static string Describe(IInputElement? e) => e switch
    {
        null => "なし",
        FrameworkElement f when f.Name.Length > 0 => $"{f.GetType().Name} {f.Name}",
        _ => e.GetType().Name,
    };
}
