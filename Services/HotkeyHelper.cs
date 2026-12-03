using System.Windows.Input;

namespace LMUGarage.Services;

public static class HotkeyHelper
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    public const uint DefaultModifiers = ModAlt;
    public const uint DefaultKey = 0x47; // G

    public static string FormatHotkey(uint modifiers, uint vk)
    {
        if (vk == 0)
        {
            modifiers = DefaultModifiers;
            vk = DefaultKey;
        }

        var parts = new List<string>();
        if ((modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((modifiers & ModShift) != 0) parts.Add("Shift");
        if ((modifiers & ModWin) != 0) parts.Add("Win");

        parts.Add(FormatVirtualKey(vk));
        return string.Join("+", parts);
    }

    public static bool TryCaptureFromKeyEvent(KeyEventArgs e, out uint modifiers, out uint vk, out string? rejectReason)
    {
        modifiers = 0;
        vk = 0;
        rejectReason = null;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Ignore pure modifier presses while user is still holding them down
        if (key is Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin
            or Key.None or Key.DeadCharProcessed)
        {
            return false;
        }

        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Control) != 0) modifiers |= ModControl;
        if ((mods & ModifierKeys.Alt) != 0) modifiers |= ModAlt;
        if ((mods & ModifierKeys.Shift) != 0) modifiers |= ModShift;
        if ((mods & ModifierKeys.Windows) != 0) modifiers |= ModWin;

        int win32Vk = KeyInterop.VirtualKeyFromKey(key);
        if (win32Vk <= 0)
        {
            rejectReason = "暂不支持该按键，请改用字母、数字或 F1~F12。";
            return false;
        }

        bool isFunctionKey = key >= Key.F1 && key <= Key.F12;
        if (modifiers == 0 && !isFunctionKey)
        {
            rejectReason = "为避免游戏内误触，普通按键请至少搭配 Alt / Ctrl / Shift 之一（F1~F12 可直接单键使用）。";
            return false;
        }

        vk = (uint)win32Vk;
        return true;
    }

    private static string FormatVirtualKey(uint vk)
    {
        if (vk >= 0x30 && vk <= 0x39)
            return ((char)vk).ToString();
        if (vk >= 0x41 && vk <= 0x5A)
            return ((char)vk).ToString();
        if (vk >= 0x70 && vk <= 0x7B)
            return $"F{vk - 0x6F}";

        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        return key switch
        {
            Key.Oem3 => "`",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemOpenBrackets => "[",
            Key.Oem6 => "]",
            Key.Oem5 => "\\",
            Key.Oem1 => ";",
            Key.OemQuotes => "'",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.Space => "Space",
            Key.Tab => "Tab",
            Key.Insert => "Insert",
            Key.Delete => "Delete",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            _ => key.ToString()
        };
    }
}
