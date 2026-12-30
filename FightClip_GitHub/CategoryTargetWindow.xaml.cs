using System.Collections.Generic;
using System.Windows;

namespace FightClip;

public enum CategoryTargetChoice { Auto, Add, CreateInside, CreateTop }

/// <summary>読み込むカテゴリーを、自分のどこに入れるか選ぶ画面。</summary>
public partial class CategoryTargetWindow : Window
{
    private readonly bool canCreate;
    public CategoryTargetChoice Choice { get; private set; }
    public CategoryItem? Selected { get; private set; }

    public CategoryTargetWindow(string name, IReadOnlyList<CategoryItem> categories, bool canCreate)
    {
        InitializeComponent();
        this.canCreate = canCreate;
        TitleText.Text = $"「{name}」を入れる場所";
        Tree.ItemsSource = categories;
        // 未分類の動画は、今あるカテゴリーに入れるか、未分類のままにする。
        if (!canCreate) InsideButton.Visibility = TopButton.Visibility = Visibility.Collapsed;
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        Selected = e.NewValue as CategoryItem;
        AddButton.IsEnabled = Selected != null;
        InsideButton.IsEnabled = Selected != null && canCreate;
    }

    private void Finish(CategoryTargetChoice choice) { Choice = choice; DialogResult = true; }
    private void Add_Click(object sender, RoutedEventArgs e) => Finish(CategoryTargetChoice.Add);
    private void Inside_Click(object sender, RoutedEventArgs e) => Finish(CategoryTargetChoice.CreateInside);
    private void Top_Click(object sender, RoutedEventArgs e) => Finish(CategoryTargetChoice.CreateTop);
    private void Auto_Click(object sender, RoutedEventArgs e) => Finish(CategoryTargetChoice.Auto);
}
