using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace FightClip;

/// <summary>
/// 動画一覧で、どの項目を表示するか。一覧の全項目がこの1つを参照するので、
/// 切り替えても一覧を作り直す必要がない。
/// </summary>
public sealed class ListDisplayOptions : INotifyPropertyChanged
{
    public static ListDisplayOptions Current { get; } = new();

    private Visibility title, recipe, start, damage, notes = Visibility.Collapsed;

    public Visibility Title { get => title; private set => Set(ref title, value); }
    public Visibility Recipe { get => recipe; private set => Set(ref recipe, value); }
    public Visibility Start { get => start; private set => Set(ref start, value); }
    public Visibility Damage { get => damage; private set => Set(ref damage, value); }
    public Visibility Notes { get => notes; private set => Set(ref notes, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(bool showTitle, bool showRecipe, bool showStart, bool showDamage, bool showNotes)
    {
        Title = ToVisibility(showTitle);
        Recipe = ToVisibility(showRecipe);
        Start = ToVisibility(showStart);
        Damage = ToVisibility(showDamage);
        Notes = ToVisibility(showNotes);
    }

    private static Visibility ToVisibility(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void Set(ref Visibility field, Visibility value, [CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
