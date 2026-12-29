using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace FightClip;

public partial class OptionsWindow : Window
{
    private readonly AppSettings settings;
    private readonly Action<AppSettings> apply;
    private readonly StorageOptions storage;
    private sealed class StorageOptions { public string Recordings=""; public string Clips=""; public string Thumbnails=""; }
    public OptionsWindow(AppSettings current, Action<AppSettings> apply, string recordings, string clips, string thumbnails)
    {
        InitializeComponent(); settings = AppSettings.Load();
        settings.CountdownSeconds = current.CountdownSeconds; settings.RecordPcAudio = current.RecordPcAudio; settings.FfmpegPath = current.FfmpegPath; settings.DefaultPlaybackSpeed = current.DefaultPlaybackSpeed; settings.DefaultVolume = current.DefaultVolume; settings.LoopPlayback = current.LoopPlayback; settings.SeekSeconds = current.SeekSeconds; settings.FineSeekSeconds = current.FineSeekSeconds; settings.Language = current.Language; settings.RecordingHotKey = current.RecordingHotKey; settings.RecordingHotKeyModifiers = current.RecordingHotKeyModifiers;
        this.apply = apply; storage = new() { Recordings=recordings, Clips=clips, Thumbnails=thumbnails }; ShowGeneral();
    }
    private TextBlock Heading(string s) => new() { Text=s, FontSize=21, FontWeight=FontWeights.Bold, Margin=new Thickness(0,0,0,16) };
    private void ShowGeneral()
    {
        ContentPanel.Children.Clear();
        ContentPanel.Children.Add(Heading("一般"));
        AddLabel("言語");
        var language = new ComboBox { Height = 34, Margin = new Thickness(0, 6, 0, 10), SelectedIndex = 0 };
        language.Items.Add("日本語");
        language.Items.Add("English（翻訳対応後に利用可能）");
        language.IsEnabled = false;
        ContentPanel.Children.Add(language);
        ContentPanel.Children.Add(new TextBlock
        {
            Text = "英語表示は翻訳対応後に有効化します。現在は日本語表示です。",
            Foreground = (System.Windows.Media.Brush)FindResource("Theme_AAB5C4"),
            TextWrapping = TextWrapping.Wrap
        });
    }
    private TextBox? hotKeyBox;
    private void ShowRecording() { ContentPanel.Children.Clear(); ContentPanel.Children.Add(Heading("録画"));
        AddLabel("録画開始・停止ホットキー");
        hotKeyBox = new TextBox { Height=36, IsReadOnly=true, Focusable=true, Cursor=System.Windows.Input.Cursors.IBeam, Text=FormatHotKey(settings.RecordingHotKey, settings.RecordingHotKeyModifiers), ToolTip="クリックしてから設定したいキーの組み合わせを押してください。" };
        hotKeyBox.PreviewKeyDown += HotKeyBox_PreviewKeyDown; ContentPanel.Children.Add(hotKeyBox);
        var hotkeyButtons = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(0,6,0,0) };
        var resetHotKey = new Button { Content="F9に戻す", Padding=new Thickness(10,5,10,5) };
        resetHotKey.Click += (_,_) => { settings.RecordingHotKey="F9"; settings.RecordingHotKeyModifiers=0; hotKeyBox.Text="F9"; };
        hotkeyButtons.Children.Add(resetHotKey); ContentPanel.Children.Add(hotkeyButtons);
        ContentPanel.Children.Add(new TextBlock { Text="録画範囲を選択した後、このキーで録画開始・停止できます。ほかのアプリが使用中の組み合わせは登録できません。", Foreground=(System.Windows.Media.Brush)FindResource("Theme_AAB5C4"), TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,8,0,8) });
        AddLabel("録画開始カウントダウン"); var c=new ComboBox { Height=34 }; c.Items.Add("なし"); c.Items.Add("3秒"); c.Items.Add("5秒"); c.Items.Add("10秒"); c.SelectedIndex=settings.CountdownSeconds switch {3=>1,5=>2,10=>3,_=>0}; c.SelectionChanged+=(_,_)=>settings.CountdownSeconds=c.SelectedIndex switch {1=>3,2=>5,3=>10,_=>0}; ContentPanel.Children.Add(c); var audio=new CheckBox { Content="PC音声も録音する", IsChecked=settings.RecordPcAudio, Margin=new Thickness(0,16,0,12) }; audio.Checked+=(_,_)=>settings.RecordPcAudio=true; audio.Unchecked+=(_,_)=>settings.RecordPcAudio=false; ContentPanel.Children.Add(audio); AddLabel("FFmpeg 実行ファイル"); var path=new TextBox { Text=settings.FfmpegPath, Height=32 }; ContentPanel.Children.Add(path); var browse=new Button { Content="参照...", Margin=new Thickness(0,7,0,0), HorizontalAlignment=HorizontalAlignment.Left }; browse.Click+=(_,_)=>{ var d=new OpenFileDialog { Filter="ffmpeg.exe|ffmpeg.exe|実行ファイル|*.exe" }; if(d.ShowDialog(this)==true) path.Text=d.FileName; }; ContentPanel.Children.Add(browse); path.TextChanged+=(_,_)=>settings.FfmpegPath=path.Text; ContentPanel.Children.Add(new TextBlock { Text="同梱版がある場合は同梱FFmpegを優先します。未指定時は従来のPATH・既定場所も確認します。", Foreground=(System.Windows.Media.Brush)FindResource("Theme_AAB5C4"), TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,12,0,0) }); var status=new TextBlock { Margin=new Thickness(0,16,0,0) }; status.Text=AppSettings.IsFfmpegAvailable(settings.FfmpegPath)?"FFmpeg：検出可能":"FFmpeg：未検出（録画・切り出し・サムネイル生成に影響します）"; ContentPanel.Children.Add(status); }

    private static string FormatHotKey(string key, int modifiers)
    {
        var parts = new System.Collections.Generic.List<string>();
        if ((modifiers & 2) != 0) parts.Add("Ctrl");
        if ((modifiers & 1) != 0) parts.Add("Alt");
        if ((modifiers & 4) != 0) parts.Add("Shift");
        if ((modifiers & 8) != 0) parts.Add("Win");
        parts.Add(key); return string.Join(" + ", parts);
    }
    private void HotKeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (key == System.Windows.Input.Key.LeftCtrl || key == System.Windows.Input.Key.RightCtrl || key == System.Windows.Input.Key.LeftAlt || key == System.Windows.Input.Key.RightAlt || key == System.Windows.Input.Key.LeftShift || key == System.Windows.Input.Key.RightShift || key == System.Windows.Input.Key.LWin || key == System.Windows.Input.Key.RWin) return;
        int vk = System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0 || key == System.Windows.Input.Key.None || key == System.Windows.Input.Key.Escape) return;
        var mods = System.Windows.Input.Keyboard.Modifiers;
        int flags = 0;
        if ((mods & System.Windows.Input.ModifierKeys.Control) != 0) flags |= 2;
        if ((mods & System.Windows.Input.ModifierKeys.Alt) != 0) flags |= 1;
        if ((mods & System.Windows.Input.ModifierKeys.Shift) != 0) flags |= 4;
        if ((mods & System.Windows.Input.ModifierKeys.Windows) != 0) flags |= 8;
        settings.RecordingHotKey = key.ToString(); settings.RecordingHotKeyModifiers = flags;
        if (hotKeyBox != null) hotKeyBox.Text = FormatHotKey(settings.RecordingHotKey, flags);
    }
    private void ShowPlayback() { ContentPanel.Children.Clear(); ContentPanel.Children.Add(Heading("再生")); AddLabel("初期再生速度"); var speed=new ComboBox { Height=34 }; double[] rates={0.1,0.25,0.5,0.75,1,1.25,1.5,2,4}; foreach(var r in rates) speed.Items.Add(new ComboBoxItem { Content=$"{r:0.##}x", Tag=r }); speed.SelectedIndex=Array.IndexOf(rates,settings.DefaultPlaybackSpeed); if(speed.SelectedIndex<0)speed.SelectedIndex=4; speed.SelectionChanged+=(_,_)=>{if(speed.SelectedItem is ComboBoxItem i)settings.DefaultPlaybackSpeed=Convert.ToDouble(i.Tag);}; ContentPanel.Children.Add(speed); AddLabel("初期音量"); var volume=new Slider { Minimum=0, Maximum=100, Value=settings.DefaultVolume, Margin=new Thickness(0,8,0,8) }; volume.ValueChanged+=(_,e)=>settings.DefaultVolume=e.NewValue; ContentPanel.Children.Add(volume); var loop=new CheckBox { Content="繰り返し再生を初期設定にする", IsChecked=settings.LoopPlayback, Margin=new Thickness(0,12,0,0) }; loop.Checked+=(_,_)=>settings.LoopPlayback=true; loop.Unchecked+=(_,_)=>settings.LoopPlayback=false; ContentPanel.Children.Add(loop);
        AddSecondsChoice("← / → キーで動く長さ", new[] { 1.0, 2, 3, 5, 10, 15, 30 }, settings.SeekSeconds, v => settings.SeekSeconds = v);
        AddSecondsChoice("Shift + ← / → キーで動く長さ", new[] { 0.1, 0.25, 0.5, 1, 2, 3 }, settings.FineSeekSeconds, v => settings.FineSeekSeconds = v);
        ContentPanel.Children.Add(new TextBlock { Text="1コマずつ動かすときは「,」（戻る）と「.」（進む）を使います。", Foreground=(System.Windows.Media.Brush)FindResource("Theme_AAB5C4"), TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,12,0,0) });
    }
    private void AddSecondsChoice(string label, double[] choices, double current, Action<double> set)
    {
        AddLabel(label);
        var box = new ComboBox { Height = 34 };
        foreach (double seconds in choices)
            box.Items.Add(new ComboBoxItem { Content = $"{seconds:0.##}秒", Tag = seconds, IsSelected = Math.Abs(seconds - current) < 0.001 });
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: double seconds }) set(seconds); };
        ContentPanel.Children.Add(box);
    }
    private void ShowLibrary() { ContentPanel.Children.Clear(); ContentPanel.Children.Add(Heading("ライブラリ")); AddLabel("保存先フォルダ"); AddFolder("録画動画",()=>storage.Recordings,p=>storage.Recordings=p); AddFolder("切り出し動画",()=>storage.Clips,p=>storage.Clips=p); AddFolder("サムネイル",()=>storage.Thumbnails,p=>storage.Thumbnails=p); ContentPanel.Children.Add(new TextBlock { Text="保存先を変更しても既存の動画やサムネイルは移動しません。", Foreground=(System.Windows.Media.Brush)FindResource("Theme_AAB5C4"), TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,16,0,0) }); }
    private void AddFolder(string label,Func<string> get,Action<string> set) { var row=new DockPanel { Margin=new Thickness(0,8,0,8) }; var b=new Button { Content="変更..." }; DockPanel.SetDock(b, Dock.Right); var t=new TextBlock { Text=get(), VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis, Margin=new Thickness(0,0,10,0) }; b.Click+=(_,_)=>{var d=new OpenFolderDialog { Title=label+"の保存先", InitialDirectory=Directory.Exists(get())?get():Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) }; if(d.ShowDialog(this)==true){set(d.FolderName);t.Text=d.FolderName;}}; row.Children.Add(b);row.Children.Add(t);ContentPanel.Children.Add(new TextBlock { Text=label, Foreground=(System.Windows.Media.Brush)FindResource("Theme_B8C2D0") });ContentPanel.Children.Add(row); }
    private void AddLabel(string s)=>ContentPanel.Children.Add(new TextBlock { Text=s, Foreground=(System.Windows.Media.Brush)FindResource("Theme_B8C2D0"), Margin=new Thickness(0,12,0,5) });
    private void ShowAbout() { ContentPanel.Children.Clear(); ContentPanel.Children.Add(Heading("About")); ContentPanel.Children.Add(new TextBlock { Text="FIGHTING GAME VIDEO LIBRARY\n\nVersion 0.1.0 β版\n\nDeveloped by puputa\n© 2026 puputa. All Rights Reserved.\n\nBETA RELEASE", FontSize=15, TextAlignment=System.Windows.TextAlignment.Center, Margin=new Thickness(0,45,0,0), LineHeight=28 }); }
    private void General_Click(object s,RoutedEventArgs e)=>ShowGeneral(); private void Recording_Click(object s,RoutedEventArgs e)=>ShowRecording(); private void Playback_Click(object s,RoutedEventArgs e)=>ShowPlayback(); private void Library_Click(object s,RoutedEventArgs e)=>ShowLibrary(); private void About_Click(object s,RoutedEventArgs e)=>ShowAbout();
    private void Save_Click(object s,RoutedEventArgs e) { settings.Save(); apply(settings); DialogResult=true; Close(); }
    private void Cancel_Click(object s,RoutedEventArgs e) { Close(); }
    public string RecordingsDirectory=>storage.Recordings; public string ClipsDirectory=>storage.Clips; public string ThumbnailsDirectory=>storage.Thumbnails;
}
