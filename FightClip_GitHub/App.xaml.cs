using System.Configuration;
using System.Data;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FightClip;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // FightClipはダークテーマ固定。ライトテーマ切替は無効化。
        ApplyTheme("Dark");
        // どの画面のタイトルバーも暗い色にそろえる。
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => UseDarkTitleBar((Window)sender)));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void UseDarkTitleBar(Window window)
    {
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        IntPtr handle = new WindowInteropHelper(window).Handle;
        int enabled = 1;
        // 対応していない古いWindowsではエラー値が返るだけで、表示は変わらない。
        if (handle != IntPtr.Zero)
            _ = DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref enabled, sizeof(int));
    }

    public static void ApplyTheme(string theme)
    {
        if (Current == null) return;
        const bool light = false; // ダークテーマのみを使用
        var values = new (string Key, string Dark, string Light)[]
        {
            ("Theme_00FF88", "#00FF88", "#00FF88"),
            ("Theme_050608", "#050608", "#F5F7FA"),
            ("Theme_14171D", "#14171D", "#F5F7FA"),
            ("Theme_171B22", "#171B22", "#F5F7FA"),
            ("Theme_181818", "#181818", "#F5F7FA"),
            ("Theme_202020", "#202020", "#F5F7FA"),
            ("Theme_202630", "#202630", "#F5F7FA"),
            ("Theme_202A38", "#202A38", "#F5F7FA"),
            ("Theme_222222", "#222222", "#F5F7FA"),
            ("Theme_222831", "#222831", "#F5F7FA"),
            ("Theme_222832", "#222832", "#F5F7FA"),
            ("Theme_242B36", "#242B36", "#F5F7FA"),
            ("Theme_252525", "#252525", "#F5F7FA"),
            ("Theme_252B34", "#252B34", "#F5F7FA"),
            ("Theme_252C37", "#252C37", "#F5F7FA"),
            ("Theme_252D39", "#252D39", "#F5F7FA"),
            ("Theme_263449", "#263449", "#FFFFFF"),
            ("Theme_292929", "#292929", "#F5F7FA"),
            ("Theme_303030", "#303030", "#FFFFFF"),
            ("Theme_303744", "#303744", "#FFFFFF"),
            ("Theme_303947", "#303947", "#FFFFFF"),
            ("Theme_303A49", "#303A49", "#FFFFFF"),
            ("Theme_303B4B", "#303B4B", "#FFFFFF"),
            ("Theme_3267B2", "#3267B2", "#3267B2"),
            ("Theme_3300FF", "#3300FF", "#F5F7FA"),
            ("Theme_343434", "#343434", "#FFFFFF"),
            ("Theme_343A44", "#343A44", "#FFFFFF"),
            ("Theme_354154", "#354154", "#FFFFFF"),
            ("Theme_356FB8", "#356FB8", "#356FB8"),
            ("Theme_383838", "#383838", "#E7ECF2"),
            ("Theme_39414D", "#39414D", "#FFFFFF"),
            ("Theme_394352", "#394352", "#FFFFFF"),
            ("Theme_394454", "#394454", "#FFFFFF"),
            ("Theme_3B485B", "#3B485B", "#FFFFFF"),
            ("Theme_3B526E", "#3B526E", "#FFFFFF"),
            ("Theme_3D638F", "#3D638F", "#E7ECF2"),
            ("Theme_414B5C", "#414B5C", "#FFFFFF"),
            ("Theme_454545", "#454545", "#E2E7EE"),
            ("Theme_454E5C", "#454E5C", "#FFFFFF"),
            ("Theme_465163", "#465163", "#FFFFFF"),
            ("Theme_465365", "#465365", "#FFFFFF"),
            ("Theme_465A76", "#465A76", "#E7ECF2"),
            ("Theme_477FCB", "#477FCB", "#477FCB"),
            ("Theme_4B5565", "#4B5565", "#FFFFFF"),
            ("Theme_526176", "#526176", "#E7ECF2"),
            ("Theme_52627A", "#52627A", "#E7ECF2"),
            ("Theme_59677B", "#59677B", "#E7ECF2"),
            ("Theme_5B91D0", "#5B91D0", "#5B91D0"),
            ("Theme_667080", "#667080", "#E7ECF2"),
            ("Theme_68768A", "#68768A", "#E7ECF2"),
            ("Theme_68768D", "#68768D", "#E7ECF2"),
            ("Theme_70A5FF", "#70A5FF", "#70A5FF"),
            ("Theme_75A9E8", "#75A9E8", "#75A9E8"),
            ("Theme_777777", "#777777", "#E7ECF2"),
            ("Theme_777F8B", "#777F8B", "#647184"),
            ("Theme_7892B5", "#7892B5", "#7892B5"),
            ("Theme_8793A4", "#8793A4", "#647184"),
            ("Theme_888888", "#888888", "#647184"),
            ("Theme_9299A5", "#9299A5", "#647184"),
            ("Theme_929EAE", "#929EAE", "#647184"),
            ("Theme_990000", "#990000", "#990000"),
            ("Theme_999999", "#999999", "#647184"),
            ("Theme_9AA7B8", "#9AA7B8", "#647184"),
            ("Theme_A5AAB3", "#A5AAB3", "#647184"),
            ("Theme_A74747", "#A74747", "#A74747"),
            ("Theme_AAAAAA", "#AAAAAA", "#647184"),
            ("Theme_AAB5C4", "#AAB5C4", "#465365"),
            ("Theme_B5BFCD", "#B5BFCD", "#465365"),
            ("Theme_B8C1CE", "#B8C1CE", "#465365"),
            ("Theme_B8C2D0", "#B8C2D0", "#465365"),
            ("Theme_BBBBBB", "#BBBBBB", "#465365"),
            ("Theme_C35D5D", "#C35D5D", "#C35D5D"),
            ("Theme_D2B46B", "#D2B46B", "#D2B46B"),
            ("Theme_D5DBE5", "#D5DBE5", "#465365"),
            ("Theme_D91B24", "#D91B24", "#D91B24"),
            ("Theme_D94A4A", "#D94A4A", "#D94A4A"),
            ("Theme_D9B56D", "#D9B56D", "#D9B56D"),
            ("Theme_D9DEE7", "#D9DEE7", "#202630"),
            ("Theme_DCE2EA", "#DCE2EA", "#202630"),
            ("Theme_DCE5F0", "#DCE5F0", "#202630"),
            ("Theme_DD2222", "#DD2222", "#DD2222"),
            ("Theme_DDDDDD", "#DDDDDD", "#202630"),
            ("Theme_E1E6EF", "#E1E6EF", "#202630"),
            ("Theme_E4C477", "#E4C477", "#E4C477"),
            ("Theme_E4E8EF", "#E4E8EF", "#202630"),
            ("Theme_E8ECF3", "#E8ECF3", "#202630"),
            ("Theme_E8EDF4", "#E8EDF4", "#202630"),
            ("Theme_F0F2F6", "#F0F2F6", "#202630"),
            ("Theme_F2C14E", "#F2C14E", "#F2C14E"),
            ("Theme_F3F4F6", "#F3F4F6", "#202630"),
            ("Theme_F3F6FA", "#F3F6FA", "#202630"),
            ("Theme_FFD166", "#FFD166", "#FFD166"),
            ("Theme_FFFFFF", "#FFFFFF", "#202630"),
            ("Theme_ScrollThumb", "#59677B", "#AAB4C2"),
            ("Theme_ScrollThumbHover", "#7892B5", "#718096"),
            ("Theme_ScrollTrack", "#252525", "#E8EDF3")
        };
        foreach (var item in values)
            Current.Resources[item.Key] = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(light ? item.Light : item.Dark));
    }
}

