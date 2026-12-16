using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DisplayProfileSwitcher.Services;

/// <summary>
/// Reads and updates Windows 11 Personalize Dark/Light theme keys in HKCU and broadcasts
/// WM_SETTINGCHANGE ("ImmersiveColorSet") so Explorer, taskbar, and open apps update immediately.
/// </summary>
public sealed class ThemeService
{
    private const string PersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";
    private const string SystemUsesLightThemeValue = "SystemUsesLightTheme";

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    public readonly record struct ThemeState(bool AppsUseLightTheme, bool SystemUsesLightTheme)
    {
        public bool IsDarkMode => !AppsUseLightTheme && !SystemUsesLightTheme;
    }

    /// <summary>
    /// Reads both AppsUseLightTheme and SystemUsesLightTheme from HKCU.
    /// </summary>
    public ThemeState? GetCurrentTheme()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey, writable: false);
            if (key is null)
            {
                return null;
            }

            bool appsLight = ReadDwordAsBool(key.GetValue(AppsUseLightThemeValue), defaultValue: true);
            bool systemLight = ReadDwordAsBool(key.GetValue(SystemUsesLightThemeValue), defaultValue: true);
            return new ThemeState(appsLight, systemLight);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Applies unified Dark Mode (true) or Light Mode (false) across both System and Apps.
    /// </summary>
    public bool SetDarkMode(bool darkMode)
    {
        bool useLight = !darkMode;
        return SetThemeState(appsUseLightTheme: useLight, systemUsesLightTheme: useLight);
    }

    /// <summary>
    /// Applies exact AppsUseLightTheme and SystemUsesLightTheme values (supporting mixed baseline restoration)
    /// and broadcasts WM_SETTINGCHANGE ("ImmersiveColorSet").
    /// </summary>
    public bool SetThemeState(bool appsUseLightTheme, bool systemUsesLightTheme)
    {
        try
        {
            ThemeState? current = GetCurrentTheme();
            if (current.HasValue &&
                current.Value.AppsUseLightTheme == appsUseLightTheme &&
                current.Value.SystemUsesLightTheme == systemUsesLightTheme)
            {
                return true;
            }

            using RegistryKey key = Registry.CurrentUser.CreateSubKey(PersonalizeSubKey, writable: true);
            key.SetValue(AppsUseLightThemeValue, appsUseLightTheme ? 1 : 0, RegistryValueKind.DWord);
            key.SetValue(SystemUsesLightThemeValue, systemUsesLightTheme ? 1 : 0, RegistryValueKind.DWord);
            key.Flush();

            BroadcastImmersiveColorSetChange();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool ReadDwordAsBool(object? raw, bool defaultValue)
    {
        return raw switch
        {
            int intVal => intVal != 0,
            uint uintVal => uintVal != 0,
            long longVal => longVal != 0,
            _ => defaultValue
        };
    }

    private static void BroadcastImmersiveColorSetChange()
    {
        try
        {
            _ = SendMessageTimeoutW(
                HWND_BROADCAST,
                WM_SETTINGCHANGE,
                IntPtr.Zero,
                "ImmersiveColorSet",
                SMTO_ABORTIFHUNG,
                1000,
                out _);
        }
        catch
        {
            // Ignore broadcast timeouts from unresponsive third-party windows.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint Msg,
        IntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);
}
