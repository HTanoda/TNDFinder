using System.Windows;
using System.Windows.Controls;
using TndFinder.Core.Network;

namespace TndFinder.App.Views;

/// <summary>接続の丸 (直径 6)。種類は <see cref="Kind"/>。<see cref="DotKind.None"/> は何も描かない (場所は 6×6 のまま)。</summary>
public partial class ConnectionDot : UserControl
{
    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(DotKind), typeof(ConnectionDot), new PropertyMetadata(DotKind.None));

    public ConnectionDot()
    {
        InitializeComponent();
    }

    public DotKind Kind
    {
        get => (DotKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }
}
