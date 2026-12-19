namespace T605.Core;

public enum ShortcutKind
{
    None,
    Keys,
    ModeToggle,
    ModePen,
    ModeMouse,
    MouseLeft,
    MouseRight,
    MouseMiddle,
    MouseWheelUp,
    MouseWheelDown
}

public sealed record ParsedShortcut(ShortcutKind Kind, int[] Keys, string Normalized)
{
    public bool IsSpecial => Kind is not ShortcutKind.Keys and not ShortcutKind.None;
}

/// <summary>Разбор строк вида "Ctrl+Z", "[", "F13", "mode:toggle", "mouse:right".</summary>
public static class ShortcutParser
{
    private static readonly Dictionary<string, int> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Return"] = 0x0D,
        ["Esc"] = 0x1B, ["Escape"] = 0x1B, ["Backspace"] = 0x08, ["Bksp"] = 0x08,
        ["Delete"] = 0x2E, ["Del"] = 0x2E, ["Insert"] = 0x2D, ["Ins"] = 0x2D,
        ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PgUp"] = 0x21,
        ["PageDown"] = 0x22, ["PgDn"] = 0x22, ["Left"] = 0x25, ["Up"] = 0x26,
        ["Right"] = 0x27, ["Down"] = 0x28,
        ["Plus"] = 0xBB, ["="] = 0xBB, ["Minus"] = 0xBD, ["-"] = 0xBD,
        ["Comma"] = 0xBC, [","] = 0xBC, ["Period"] = 0xBE, ["."] = 0xBE,
        ["Slash"] = 0xBF, ["/"] = 0xBF, ["Backslash"] = 0xDC, ["\\"] = 0xDC,
        ["Semicolon"] = 0xBA, [";"] = 0xBA, ["Quote"] = 0xDE, ["'"] = 0xDE,
        ["Grave"] = 0xC0, ["`"] = 0xC0, ["["] = 0xDB, ["LeftBracket"] = 0xDB,
        ["]"] = 0xDD, ["RightBracket"] = 0xDD,
        ["NumLock"] = 0x90, ["CapsLock"] = 0x14, ["PrintScreen"] = 0x2C, ["Pause"] = 0x13,
        ["Apps"] = 0x5D, ["Menu"] = 0x5D,
        ["Numpad0"] = 0x60, ["Numpad1"] = 0x61, ["Numpad2"] = 0x62, ["Numpad3"] = 0x63,
        ["Numpad4"] = 0x64, ["Numpad5"] = 0x65, ["Numpad6"] = 0x66, ["Numpad7"] = 0x67,
        ["Numpad8"] = 0x68, ["Numpad9"] = 0x69, ["NumpadMultiply"] = 0x6A,
        ["NumpadAdd"] = 0x6B, ["NumpadSubtract"] = 0x6D, ["NumpadDecimal"] = 0x6E,
        ["NumpadDivide"] = 0x6F, ["NumpadEnter"] = 0x0D,
        ["VolumeMute"] = 0xAD, ["VolumeDown"] = 0xAE, ["VolumeUp"] = 0xAF,
        ["MediaNext"] = 0xB0, ["MediaPrev"] = 0xB1, ["MediaStop"] = 0xB2,
        ["MediaPlayPause"] = 0xB3, ["LaunchMail"] = 0xB4, ["LaunchMediaSelect"] = 0xB5,
        ["LaunchApp1"] = 0xB6, ["LaunchApp2"] = 0xB7, ["Calculator"] = 0xB7,
        ["BrowserHome"] = 0xAC, ["BrowserBack"] = 0xA6, ["BrowserForward"] = 0xA7,
        ["BrowserRefresh"] = 0xA8, ["BrowserStop"] = 0xA9, ["BrowserSearch"] = 0xAA,
        ["BrowserFavorites"] = 0xAB,
        ["LeftCtrl"] = 0xA2, ["RightCtrl"] = 0xA3, ["LeftAlt"] = 0xA4, ["RightAlt"] = 0xA5,
        ["LeftShift"] = 0xA0, ["RightShift"] = 0xA1, ["LeftWin"] = 0x5B, ["RightWin"] = 0x5C
    };

    private static readonly Dictionary<string, int> ModifierAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = 0xA2, ["Control"] = 0xA2,
        ["Alt"] = 0xA4,
        ["Shift"] = 0xA0,
        ["Win"] = 0x5B, ["Windows"] = 0x5B, ["Super"] = 0x5B,
        ["RAlt"] = 0xA5, ["AltGr"] = 0xA5, ["RCtrl"] = 0xA3, ["RShift"] = 0xA1
    };

    public static ParsedShortcut Parse(string? text)
    {
        string original = (text ?? "").Trim();
        if (original.Length == 0 || original.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            original.Equals("off", StringComparison.OrdinalIgnoreCase))
            return new ParsedShortcut(ShortcutKind.None, [], "");

        string lower = original.ToLowerInvariant();
        switch (lower)
        {
            case "mode:toggle": return new ParsedShortcut(ShortcutKind.ModeToggle, [], "mode:toggle");
            case "mode:pen": return new ParsedShortcut(ShortcutKind.ModePen, [], "mode:pen");
            case "mode:mouse": return new ParsedShortcut(ShortcutKind.ModeMouse, [], "mode:mouse");
            case "mouse:left": return new ParsedShortcut(ShortcutKind.MouseLeft, [], "mouse:left");
            case "mouse:right": return new ParsedShortcut(ShortcutKind.MouseRight, [], "mouse:right");
            case "mouse:middle": return new ParsedShortcut(ShortcutKind.MouseMiddle, [], "mouse:middle");
            case "mouse:wheelup": return new ParsedShortcut(ShortcutKind.MouseWheelUp, [], "mouse:wheelup");
            case "mouse:wheeldown": return new ParsedShortcut(ShortcutKind.MouseWheelDown, [], "mouse:wheeldown");
        }

        // "+" сам по себе — это клавиша Plus. "Ctrl++" тоже понимаем.
        if (original == "+")
            return new ParsedShortcut(ShortcutKind.Keys, [0xBB], "Plus");
        string work = original;
        int trailingPluses = 0;
        while (work.Length > 0 && work[^1] == '+')
        {
            trailingPluses++;
            work = work[..^1];
        }
        var tokens = work.Split('+', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        if (trailingPluses > 0)
            tokens.Add("Plus");
        if (tokens.Count == 0)
            return new ParsedShortcut(ShortcutKind.None, [], "");

        var keys = new List<int>();
        foreach (string token in tokens)
        {
            if (ModifierAliases.TryGetValue(token, out int mod))
            {
                keys.Add(mod);
                continue;
            }
            int? key = ParseKey(token);
            if (key.HasValue)
            {
                keys.Add(key.Value);
                continue;
            }
            return new ParsedShortcut(ShortcutKind.None, [], "");
        }

        if (keys.Count == 0)
            return new ParsedShortcut(ShortcutKind.None, [], "");

        // Модификаторы всегда идут первыми, затем основные клавиши.
        var ordered = new List<int>();
        foreach (int k in keys)
            if (IsModifier(k) && !ordered.Contains(k))
                ordered.Add(k);
        foreach (int k in keys)
            if (!IsModifier(k))
                ordered.Add(k);
        if (ordered.Count == 0)
            return new ParsedShortcut(ShortcutKind.None, [], "");

        string normalized = string.Join("+", ordered.Select(KeyName));
        return new ParsedShortcut(ShortcutKind.Keys, ordered.ToArray(), normalized);
    }

    private static int? ParseKey(string token)
    {
        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z') return c;
            if (c is >= '0' and <= '9') return c;
        }
        if ((token.StartsWith('F') || token.StartsWith('f')) &&
            int.TryParse(token.AsSpan(1), out int fn) && fn is >= 1 and <= 24)
            return 0x70 + (fn - 1);
        if (NamedKeys.TryGetValue(token, out int vk))
            return vk;
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(token.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out int hex) &&
            hex > 0 && hex < 256)
            return hex;
        return null;
    }

    public static bool IsModifier(int vk) =>
        vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    private static string KeyName(int vk)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x70 + 1);
        return vk switch
        {
            0xA0 => "LeftShift", 0xA1 => "RightShift", 0xA2 => "Ctrl", 0xA3 => "RCtrl",
            0xA4 => "Alt", 0xA5 => "AltGr", 0x5B => "Win", 0x5C => "RWin",
            0xBB => "Plus", 0xBD => "Minus", 0xDB => "[", 0xDD => "]",
            _ => NamedKeys.FirstOrDefault(kv => kv.Value == vk).Key ?? $"0x{vk:X2}"
        };
    }
}
