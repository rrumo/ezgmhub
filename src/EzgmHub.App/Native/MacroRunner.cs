using EzgmHub.Models;
using EzgmHub.Services;

namespace EzgmHub.Native;

/// <summary>Plays a macro: each step is a key combo ("Ctrl+Shift+S", "F5", "Enter") followed by a delay.</summary>
public static class MacroRunner
{
    private static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = 0x11, ["Control"] = 0x11, ["Shift"] = 0x10, ["Alt"] = 0x12, ["Win"] = 0x5B,
        ["Enter"] = 0x0D, ["Esc"] = 0x1B, ["Escape"] = 0x1B, ["Tab"] = 0x09, ["Space"] = 0x20,
        ["Backspace"] = 0x08, ["Delete"] = 0x2E, ["Del"] = 0x2E, ["Insert"] = 0x2D, ["Home"] = 0x24, ["End"] = 0x23,
        ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27,
        ["PrintScreen"] = 0x2C, ["PrtSc"] = 0x2C, ["Pause"] = 0x13, ["CapsLock"] = 0x14,
        ["-"] = 0xBD, ["="] = 0xBB, [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF, [";"] = 0xBA, ["'"] = 0xDE,
        ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC, ["`"] = 0xC0,
        ["VolumeUp"] = 0xAF, ["VolumeDown"] = 0xAE, ["Mute"] = 0xAD, ["PlayPause"] = 0xB3,
    };

    public static ushort[]? Parse(string? combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return null;
        var keys = new List<ushort>();
        foreach (var raw in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Named.TryGetValue(raw, out var vk)) keys.Add(vk);
            // ASCII only: char.IsLetterOrDigit accepted '가' or 'é' and sent their UTF-16 value as a random VK code.
            else if (raw.Length == 1 && char.IsAsciiLetterOrDigit(raw[0])) keys.Add((ushort)char.ToUpperInvariant(raw[0]));
            else if (raw.Length >= 2 && (raw[0] == 'F' || raw[0] == 'f') && int.TryParse(raw[1..], out int f) && f is >= 1 and <= 24)
                keys.Add((ushort)(0x6F + f));
            else return null;
        }
        return keys.Count > 0 ? keys.ToArray() : null;
    }

    private static readonly SemaphoreSlim _gate = new(1, 1);

    public static async Task RunAsync(MacroDef macro)
    {
        // Two presses in a row interleaved the key-downs / key-ups of both runs (stuck modifiers).
        if (!await _gate.WaitAsync(0)) return;
        try
        {
            await RunCoreAsync(macro);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Macro", $"Macro {macro.Name} failed: {ex.Message}");
        }
        finally { _gate.Release(); }
    }

    private static async Task RunCoreAsync(MacroDef macro)
    {
        foreach (var step in macro.Steps ?? [])
        {
            if (step == null) continue;
            var vks = Parse(step.Keys);
            if (vks == null)
            {
                AppLogger.Warn("Macro", $"Skipping unknown keys '{step.Keys}' in {macro.Name}");
                continue;
            }
            Win32Interop.SendKeyCombo(vks);
            await Task.Delay(Math.Clamp(step.DelayMs, 0, 5000));
        }
    }
}
