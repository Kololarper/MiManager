using System.Runtime.InteropServices;
using XiControl.SystemIntegration;

namespace XiControl.Extensions;

/// <summary>
/// Descriptor for an assignable action (upstream built-in or fork custom extension)
/// surfaced in Touchpad Heavy Press and Key Remapping dropdowns.
/// </summary>
public sealed record ActionOption(string Id, string LabelKey, bool NeedsCommand = false, bool IsCustom = false);

/// <summary>
/// Intercepts custom fork action IDs (e.g. for "Hard press touchpad to do...", Mi button, Copilot key)
/// before falling back to upstream's <see cref="Input.KeyRouter.Run"/>.
/// Adding new actions here requires zero edits to upstream files.
/// </summary>
internal sealed class CustomActionRunner
{
    private const byte VK_LWIN = 0x5B, VK_CONTROL = 0x11, VK_SHIFT = 0x10, VK_MENU = 0x12;
    private const byte VK_VOLUME_MUTE = 0xAD;
    private const byte VK_A = 0x41, VK_D = 0x44, VK_N = 0x4E, VK_V = 0x56, VK_W = 0x57, VK_OEM_PERIOD = 0xBE;
    private const uint KEYEVENTF_KEYUP = 0x02;
    private const uint ASFW_ANY = uint.MaxValue;

    public Action<bool>? OnMicToggled;

    /// <summary>Extra actions added by this fork beyond upstream's built-in list.</summary>
    public static IReadOnlyList<ActionOption> CustomOptions { get; } =
    [
        new("ext:winquick", "ext.action.winquick", IsCustom: true),
        new("ext:winnotif", "ext.action.winnotif", IsCustom: true),
        new("ext:mute", "ext.action.mute", IsCustom: true),
        new("ext:micmute", "ext.action.micmute", IsCustom: true),
        new("ext:desktop", "ext.action.desktop", IsCustom: true),
        new("ext:clipboard", "ext.action.clipboard", IsCustom: true),
        new("ext:emoji", "ext.action.emoji", IsCustom: true),
        new("ext:closetab", "ext.action.closetab", IsCustom: true),
        new("ext:lock", "ext.action.lock", IsCustom: true),
        new("ext:hotkey", "ext.action.hotkey", NeedsCommand: true, IsCustom: true),
    ];

    /// <summary>Returns true if <paramref name="action"/> was handled as a fork extension action.</summary>
    public bool TryRun(string? action, string? command)
    {
        if (string.IsNullOrEmpty(action) || !action.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
            return false;

        switch (action.ToLowerInvariant())
        {
            case "ext:winquick":
                _ = AllowSetForegroundWindow(ASFW_ANY);
                SendChord([VK_LWIN], VK_A);
                return true;

            case "ext:winnotif":
                _ = AllowSetForegroundWindow(ASFW_ANY);
                SendChord([VK_LWIN], VK_N);
                return true;

            case "ext:mute":
                TapKey(VK_VOLUME_MUTE);
                return true;

            case "ext:micmute":
                try
                {
                    using var mic = new MicControl();
                    if (mic.Available)
                    {
                        bool next = !(mic.GetMute() == true);
                        mic.SetMute(next);
                        OnMicToggled?.Invoke(next);
                    }
                }
                catch (Exception ex) { Log.Ex("CustomActionRunner.MicMute", ex); }
                return true;

            case "ext:desktop":
                SendChord([VK_LWIN], VK_D);
                return true;

            case "ext:clipboard":
                SendChord([VK_LWIN], VK_V);
                return true;

            case "ext:emoji":
                SendChord([VK_LWIN], VK_OEM_PERIOD);
                return true;

            case "ext:closetab":
                SendChord([VK_CONTROL], VK_W);
                return true;

            case "ext:lock":
                try { _ = LockWorkStation(); }
                catch (Exception ex) { Log.Ex("CustomActionRunner.Lock", ex); }
                return true;

            case "ext:hotkey":
                if (!string.IsNullOrWhiteSpace(command))
                    SendParsedChord(command);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Parses a human-readable chord such as "Ctrl+Shift+T" or "Alt+F4" and synthesizes keystrokes.</summary>
    public static void SendParsedChord(string chordText)
    {
        var parts = chordText.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return;

        var mods = new List<byte>();
        byte mainKey = 0;

        foreach (var p in parts)
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl" or "control": mods.Add(VK_CONTROL); break;
                case "shift": mods.Add(VK_SHIFT); break;
                case "alt": mods.Add(VK_MENU); break;
                case "win" or "windows" or "meta": mods.Add(VK_LWIN); break;
                default:
                    if (TryParseMainKey(p, out byte vk))
                        mainKey = vk;
                    break;
            }
        }

        if (mainKey != 0)
            SendChord(mods.ToArray(), mainKey);
    }

    private static bool TryParseMainKey(string token, out byte vk)
    {
        vk = 0;
        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = (byte)c;
                return true;
            }
        }

        if ((token.StartsWith('F') || token.StartsWith('f')) &&
            int.TryParse(token.AsSpan(1), out int fn) && fn is >= 1 and <= 24)
        {
            vk = (byte)(0x70 + fn - 1);
            return true;
        }

        vk = token.ToLowerInvariant() switch
        {
            "tab" => 0x09,
            "enter" or "return" => 0x0D,
            "esc" or "escape" => 0x1B,
            "space" => 0x20,
            "pgup" or "pageup" => 0x21,
            "pgdn" or "pagedown" => 0x22,
            "end" => 0x23,
            "home" => 0x24,
            "left" => 0x25,
            "up" => 0x26,
            "right" => 0x27,
            "down" => 0x28,
            "ins" or "insert" => 0x2D,
            "del" or "delete" => 0x2E,
            "backspace" or "bs" => 0x08,
            _ => 0,
        };
        return vk != 0;
    }

    private static void TapKey(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private static void SendChord(ReadOnlySpan<byte> modifiers, byte vk)
    {
        foreach (byte m in modifiers)
            keybd_event(m, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        for (int i = modifiers.Length - 1; i >= 0; i--)
            keybd_event(modifiers[i], 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();
}
