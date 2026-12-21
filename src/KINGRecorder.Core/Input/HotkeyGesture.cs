using System;
using System.Collections.Generic;
using System.Linq;

namespace KINGRecorder.Core.Input;

/// <summary>Modifier keys of a global hotkey (values match the Win32 MOD_* flags).</summary>
[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Windows = 0x0008,
}

/// <summary>
/// A global hotkey such as "Ctrl+Shift+R": modifiers plus one Win32 virtual key. Parsing accepts letters, digits,
/// F1–F24, and common named keys, case-insensitively; at least one modifier is required (except for F13–F24 and
/// Print Screen/Pause, which are safe on their own).
/// </summary>
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, uint VirtualKey, string KeyName)
{
    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["PrintScreen"] = 0x2C,
        ["PrtSc"] = 0x2C,
        ["Pause"] = 0x13,
        ["Insert"] = 0x2D,
        ["Delete"] = 0x2E,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["Tab"] = 0x09,
        ["Enter"] = 0x0D,
        ["Esc"] = 0x1B,
        ["Escape"] = 0x1B,
    };

    private static readonly Dictionary<string, HotkeyModifiers> ModifierNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = HotkeyModifiers.Control,
        ["Control"] = HotkeyModifiers.Control,
        ["Shift"] = HotkeyModifiers.Shift,
        ["Alt"] = HotkeyModifiers.Alt,
        ["Win"] = HotkeyModifiers.Windows,
        ["Windows"] = HotkeyModifiers.Windows,
    };

    /// <summary>Parses a gesture; returns false with a reason for invalid text.</summary>
    public static bool TryParse(string? text, out HotkeyGesture gesture, out string error)
    {
        gesture = default;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "The shortcut is empty.";
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            error = "The shortcut does not contain a key.";
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            if (!ModifierNames.TryGetValue(part, out var modifier))
            {
                error = $"'{part}' is not a modifier (use Ctrl, Shift, Alt or Win).";
                return false;
            }

            if ((modifiers & modifier) != 0)
            {
                error = $"'{part}' appears twice.";
                return false;
            }

            modifiers |= modifier;
        }

        var key = parts[^1];
        if (!TryParseKey(key, out var virtualKey, out var keyName))
        {
            error = $"'{key}' is not a supported key.";
            return false;
        }

        var standalone = virtualKey is 0x2C or 0x13 || (virtualKey >= 0x7C && virtualKey <= 0x87); // PrtSc, Pause, F13-F24
        if (modifiers == HotkeyModifiers.None && !standalone)
        {
            error = "Add at least one modifier (Ctrl, Shift, Alt or Win).";
            return false;
        }

        gesture = new HotkeyGesture(modifiers, virtualKey, keyName);
        return true;
    }

    private static bool TryParseKey(string key, out uint virtualKey, out string keyName)
    {
        virtualKey = 0;
        keyName = key;
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
        {
            var upper = char.ToUpperInvariant(key[0]);
            virtualKey = upper;
            keyName = upper.ToString();
            return true;
        }

        if ((key[0] == 'F' || key[0] == 'f') && int.TryParse(key.AsSpan(1), out var number) && number is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x70 + number - 1);
            keyName = $"F{number}";
            return true;
        }

        if (NamedKeys.TryGetValue(key, out virtualKey))
        {
            keyName = NamedKeys.Keys.First(name => string.Equals(name, key, StringComparison.OrdinalIgnoreCase));
            return true;
        }

        return false;
    }

    /// <summary>Normalized text, e.g. "Ctrl+Shift+R".</summary>
    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & HotkeyModifiers.Control) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((Modifiers & HotkeyModifiers.Alt) != 0)
        {
            parts.Add("Alt");
        }

        if ((Modifiers & HotkeyModifiers.Shift) != 0)
        {
            parts.Add("Shift");
        }

        if ((Modifiers & HotkeyModifiers.Windows) != 0)
        {
            parts.Add("Win");
        }

        parts.Add(KeyName);
        return string.Join("+", parts);
    }
}
