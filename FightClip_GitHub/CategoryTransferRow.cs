using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace FightClip;

/// <summary>書き出し・読み込みの画面で、カテゴリー1つを表す行。</summary>
public class CategoryTransferRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // null は未分類の行
    public Guid? CategoryId { get; init; }
    public string Name { get; init; } = "";
    public CategoryTransferRow? Parent { get; init; }
    public List<CategoryTransferRow> Children { get; } = new();
    public string CountText { get; set; } = "";

    public int Depth => Parent == null ? 0 : Parent.Depth + 1;
    public Thickness Indent => new(Depth * 24, 0, 0, 0);

    private bool isChecked;
    // 親を切り替えると、子もすべて同じになる。子だけを後から外すこともできる。
    public bool IsChecked
    {
        get => isChecked;
        set
        {
            isChecked = value;
            Notify(nameof(IsChecked));
            foreach (CategoryTransferRow child in Children)
                child.IsChecked = value;
        }
    }

    // 自分か、下のどれかが選ばれているか
    public bool IsNeeded => IsChecked || Children.Any(c => c.IsNeeded);
}
