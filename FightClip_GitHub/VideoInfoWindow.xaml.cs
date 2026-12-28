using System.Windows;
using System.Linq;

namespace FightClip;

public partial class VideoInfoWindow : Window
{
    private readonly VideoItem video;

    public VideoInfoWindow(VideoItem item)
    {
        InitializeComponent();
        video = item;
        TitleBox.Text = item.DisplayTitle;
        NotesBox.Text = item.Notes;
        RecipeBox.Text = item.ComboRecipe;
        ConditionBox.Text = item.StartCondition;
        DamageBox.Text = item.Damage;
        PlayerBox.Text = item.PlayerName;
        OpponentBox.Text = item.OpponentName;
        ResultBox.SelectedIndex = item.MatchResult switch { "勝ち" => 1, "負け" => 2, "引き分け" => 3, _ => 0 };
        MatchDatePicker.SelectedDate = item.MatchDate;
        TagsBox.Text = string.Join(", ", item.Tags ?? new System.Collections.Generic.List<string>());
        FavoriteCheckBox.IsChecked = item.IsFavorite;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        video.DisplayTitle = TitleBox.Text.Trim();
        video.Notes = NotesBox.Text;
        video.ComboRecipe = RecipeBox.Text;
        video.StartCondition = ConditionBox.Text;
        video.Damage = DamageBox.Text;
        video.PlayerName = PlayerBox.Text.Trim();
        video.OpponentName = OpponentBox.Text.Trim();
        video.MatchResult = (ResultBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "未設定";
        video.MatchDate = MatchDatePicker.SelectedDate;
        video.Tags = TagsBox.Text.Split(new[] { ",", "、", "\n" }, System.StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(System.StringComparer.CurrentCultureIgnoreCase).ToList();
        video.IsFavorite = FavoriteCheckBox.IsChecked == true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
