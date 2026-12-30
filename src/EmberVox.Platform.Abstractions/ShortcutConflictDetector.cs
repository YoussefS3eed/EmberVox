namespace EmberVox.Platform.Abstractions;

public sealed record ShortcutConflictInfo(string ActionName, string Scope, string Message);

/// <summary>
/// Detects reserved OS / application shortcuts and disallowed system keys (e.g. PrintScreen,
/// Pause, ScrollLock, NumLock, CapsLock) so users cannot break everyday typing or screenshots.
/// </summary>
public static class ShortcutConflictDetector
{
    private static readonly Dictionary<int, (string Action, string Scope)> ReservedCtrlKeys = new()
    {
        [0x43] = ("Copy", "every app"),       // C
        [0x56] = ("Paste", "every app"),      // V
        [0x58] = ("Cut", "every app"),        // X
        [0x5A] = ("Undo", "every app"),       // Z
        [0x59] = ("Redo", "every app"),       // Y
        [0x41] = ("Select All", "every app"), // A
        [0x53] = ("Save", "every app"),       // S
        [0x46] = ("Find", "every app"),       // F
        [0x4E] = ("New", "every app"),        // N
        [0x57] = ("Close tab", "every app"),  // W
        [0x54] = ("New tab", "every app"),    // T
        [0x50] = ("Print", "every app"),      // P
    };

    public static ShortcutConflictInfo? Check(HotkeyBinding? binding)
    {
        if (binding is null || binding.VkCodes.Length == 0)
            return null;

        // Explicitly reject Print Screen and system lock keys (standalone or inside any chord)
        foreach (var vk in binding.VkCodes)
        {
            switch (vk)
            {
                case HotkeyBinding.VkPrintScreen:
                    return new ShortcutConflictInfo("Print Screen", "Windows", "Print Screen can't be used as a shortcut.");
                case HotkeyBinding.VkPause:
                    return new ShortcutConflictInfo("Pause/Break", "Windows", "Pause/Break can't be used as a shortcut.");
                case HotkeyBinding.VkScroll:
                    return new ShortcutConflictInfo("Scroll Lock", "Windows", "Scroll Lock can't be used as a shortcut.");
                case HotkeyBinding.VkNumLock:
                    return new ShortcutConflictInfo("Num Lock", "Windows", "Num Lock can't be used as a shortcut.");
                case HotkeyBinding.VkCapsLock:
                    return new ShortcutConflictInfo("Caps Lock", "Windows", "Caps Lock can't be used as a shortcut.");
            }
        }

        var norm = binding.VkCodes.Select(HotkeyBinding.CanonicalVk).ToHashSet();

        // Exact 2-key Ctrl + letter conflict
        if (norm.Count == 2 && norm.Contains(HotkeyBinding.VkControl))
        {
            var other = norm.First(vk => vk != HotkeyBinding.VkControl);
            if (ReservedCtrlKeys.TryGetValue(other, out var info))
            {
                var label = binding.DisplayText();
                return new ShortcutConflictInfo(info.Action, info.Scope, $"{label} is {info.Action} in {info.Scope}.");
            }
        }

        // Exact 2-key Alt + F4 conflict
        if (norm.Count == 2 && norm.Contains(HotkeyBinding.VkMenu) && norm.Contains(0x73)) // VK_F4
        {
            return new ShortcutConflictInfo("Close window", "Windows", "Alt+F4 is Close window in Windows.");
        }

        return null;
    }
}
