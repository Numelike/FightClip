
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FightClip;

public class CategoryItem : INotifyPropertyChanged
{
    // カテゴリー固有のID
    public Guid Id { get; set; } = Guid.NewGuid();

    // カテゴリー名
    private string name = "";

    public string Name
    {
        get => name;
        set
        {
            if (name == value)
                return;

            name = value;
            OnPropertyChanged();
        }
    }

    // 子カテゴリー
    public ObservableCollection<CategoryItem> Children { get; set; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}
