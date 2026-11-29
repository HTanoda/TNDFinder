using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.App.Help;
using TndFinder.Core.Settings;

namespace TndFinder.App.ViewModels;

/// <summary>「使い方」の窓 (<see cref="Views.HelpWindow"/>)。窓を開くたびに、今のキーマップで中身を作る (設計書 2026-11-22 の 5.4)。</summary>
public sealed partial class HelpViewModel : ObservableObject
{
    [ObservableProperty]
    private HelpTopic? _selectedTopic;

    public HelpViewModel(Keymap keymap)
    {
        Topics = HelpContent.Build(keymap);
        _selectedTopic = Topics.FirstOrDefault();
    }

    public IReadOnlyList<HelpTopic> Topics { get; }
}
