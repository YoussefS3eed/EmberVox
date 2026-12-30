namespace EmberVox.Platform.Abstractions;

/// <summary>Display token for a single keycap in the UI or shortcut recorder.</summary>
public sealed record HotkeyToken(int VkCode, string Label, string? SideTag = null);

/// <summary>
/// Configurable global keyboard shortcut supporting:
/// - Modifier chords (e.g. Ctrl+Win, Ctrl+Alt)
/// - Modifier + key combos (e.g. Ctrl+K, Ctrl+M, Ctrl+Alt+D)
/// - Single modifier or function/special keys (e.g. Left Ctrl, Right Alt, F13)
/// </summary>
public sealed class HotkeyBinding
{
    public const int VkShift = 0x10;
    public const int VkControl = 0x11;
    public const int VkMenu = 0x12; // Alt
    public const int VkLShift = 0xA0;
    public const int VkRShift = 0xA1;
    public const int VkLControl = 0xA2;
    public const int VkRControl = 0xA3;
    public const int VkLMenu = 0xA4;
    public const int VkRMenu = 0xA5;
    public const int VkLWin = 0x5B;
    public const int VkRWin = 0x5C;
    public const int VkEscape = 0x1B;
    public const int VkReturn = 0x0D;
    public const int VkCapsLock = 0x14;
    public const int VkNumLock = 0x90;
    public const int VkSpace = 0x20;
    public const int VkInsert = 0x2D;
    public const int VkScroll = 0x91;
    public const int VkPause = 0x13;
    public const int VkPrintScreen = 0x2C;

    public static bool IsDisallowedSystemKey(int vk) =>
        vk is VkPrintScreen or VkPause or VkScroll or VkNumLock or VkCapsLock;

    public HotkeyBinding() { }

    public HotkeyBinding(int[] vkCodes, bool anySideModifiers = true)
    {
        VkCodes = NormalizeCodes(vkCodes, anySideModifiers);
        AnySideModifiers = anySideModifiers;
    }

    public int[] VkCodes { get; set; } = [VkControl, VkLWin];
    public bool AnySideModifiers { get; set; } = true;

    public static HotkeyBinding DefaultDictation() => new([VkControl, VkLWin], anySideModifiers: true);

    public static HotkeyBinding FromRawPressed(IEnumerable<int> rawVkCodes, bool preferAnySideForChords = true)
    {
        var rawList = rawVkCodes.Distinct().ToList();
        if (rawList.Count == 0)
            return DefaultDictation();

        // A single specific modifier (e.g. Left Ctrl, Right Alt) preserves side specificity!
        if (rawList.Count == 1 && IsSpecificSideModifier(rawList[0]))
            return new HotkeyBinding([rawList[0]], anySideModifiers: false);

        return new HotkeyBinding(rawList.ToArray(), anySideModifiers: preferAnySideForChords);
    }

    public bool ContainsWindowsKey() =>
        VkCodes.Any(vk => vk is VkLWin or VkRWin);

    public bool ContainsAltKey() =>
        VkCodes.Any(vk => vk is VkMenu or VkLMenu or VkRMenu);

    public bool IsValid() => IsValidBinding(VkCodes);

    public string DisplayText()
    {
        var tokens = GetDisplayTokens();
        if (tokens.Count == 0) return "None";
        if (tokens.Count == 1 && tokens[0].SideTag is { Length: > 0 } side)
            return $"{(side == "L" ? "Left" : "Right")} {tokens[0].Label}";
        return string.Join("+", tokens.Select(t => t.Label));
    }

    public IReadOnlyList<HotkeyToken> GetDisplayTokens()
    {
        if (VkCodes.Length == 0) return [];
        var ordered = OrderForDisplay(VkCodes);
        var showSide = !AnySideModifiers && ordered.Count == 1 && IsSpecificSideModifier(ordered[0]);
        return ordered.Select(vk =>
        {
            var side = showSide ? GetSideTag(vk) : null;
            return new HotkeyToken(vk, VkToShortLabel(vk), side);
        }).ToList();
    }

    public bool MatchesPressed(IReadOnlySet<int> currentlyDownRawVks)
    {
        if (VkCodes.Length == 0 || currentlyDownRawVks.Count == 0)
            return false;

        if (AnySideModifiers)
        {
            var downNorm = new HashSet<int>();
            foreach (var vk in currentlyDownRawVks)
                downNorm.Add(CanonicalVk(vk));

            var reqNorm = VkCodes.Select(CanonicalVk).ToHashSet();
            if (!reqNorm.All(downNorm.Contains))
                return false;

            // Ensure no extra non-modifier key or extra modifier is held beyond the binding
            // (so Ctrl+Win doesn't accidentally fire on Ctrl+Win+Shift+S!)
            return downNorm.SetEquals(reqNorm);
        }

        // Exact side-specific match (e.g. Left Ctrl only, Right Alt only)
        var reqExact = VkCodes.ToHashSet();
        return currentlyDownRawVks.SetEquals(reqExact);
    }

    public bool EqualsBinding(HotkeyBinding? other)
    {
        if (other is null) return false;
        if (AnySideModifiers != other.AnySideModifiers) return false;
        return VkCodes.OrderBy(x => x).SequenceEqual(other.VkCodes.OrderBy(x => x));
    }

    public static bool IsModifierVk(int vk) =>
        vk is VkShift or VkLShift or VkRShift
           or VkControl or VkLControl or VkRControl
           or VkMenu or VkLMenu or VkRMenu
           or VkLWin or VkRWin;

    public static bool IsSpecificSideModifier(int vk) =>
        vk is VkLShift or VkRShift or VkLControl or VkRControl or VkLMenu or VkRMenu or VkLWin or VkRWin;

    public static string? GetSideTag(int vk) => vk switch
    {
        VkLShift or VkLControl or VkLMenu or VkLWin => "L",
        VkRShift or VkRControl or VkRMenu or VkRWin => "R",
        _ => null
    };

    public static int CanonicalVk(int vk) => vk switch
    {
        VkLShift or VkRShift => VkShift,
        VkLControl or VkRControl => VkControl,
        VkLMenu or VkRMenu => VkMenu,
        VkRWin => VkLWin,
        _ => vk
    };

    public static bool IsAllowedSingleKey(int vk)
    {
        if (IsDisallowedSystemKey(vk)) return false;
        if (IsModifierVk(vk)) return true;
        // Function keys F1–F24
        if (vk is >= 0x70 and <= 0x87) return true;
        // Insert is allowed standalone; PrtSc/Pause/ScrLk/NumLk/CapsLk are explicitly disallowed
        return vk == VkInsert;
    }

    public static bool IsValidBinding(IReadOnlyCollection<int> vkCodes)
    {
        if (vkCodes.Count == 0) return false;
        if (vkCodes.Contains(VkEscape)) return false;
        if (vkCodes.Any(IsDisallowedSystemKey)) return false;
        if (vkCodes.Count == 1)
            return IsAllowedSingleKey(vkCodes.First());

        // Multi-key chord: requires at least one modifier key
        return vkCodes.Any(IsModifierVk);
    }

    public static string VkToShortLabel(int vk) => vk switch
    {
        VkControl or VkLControl or VkRControl => "Ctrl",
        VkMenu or VkLMenu or VkRMenu => "Alt",
        VkShift or VkLShift or VkRShift => "Shift",
        VkLWin or VkRWin => "Win",
        VkSpace => "Space",
        VkReturn => "Enter",
        VkEscape => "Esc",
        VkCapsLock => "Caps",
        VkNumLock => "NumLk",
        VkInsert => "Ins",
        VkScroll => "ScrLk",
        VkPause => "Pause",
        VkPrintScreen => "PrtSc",
        0x09 => "Tab",
        0x08 => "Bksp",
        0x2E => "Del",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PgUp",
        0x22 => "PgDn",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        0xC0 => "`",
        0xBD => "-",
        0xBB => "=",
        0xDB => "[",
        0xDD => "]",
        0xDC => "\\",
        0xBA => ";",
        0xDE => "'",
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        _ => $"0x{vk:X2}"
    };

    private static int[] NormalizeCodes(IEnumerable<int> codes, bool anySide)
    {
        var list = codes.Select(vk => anySide ? CanonicalVk(vk) : vk).Distinct().ToList();
        return OrderForDisplay(list).ToArray();
    }

    private static List<int> OrderForDisplay(IEnumerable<int> codes) =>
        codes.OrderBy(ModifierSortRank).ThenBy(vk => vk).ToList();

    private static int ModifierSortRank(int vk) => CanonicalVk(vk) switch
    {
        VkControl => 0,
        VkShift => 1,
        VkMenu => 2,
        VkLWin => 3,
        _ => 10
    };
}

/// <summary>
/// Pure, deterministic key-chord state machine backing WindowsGlobalHotkeyService.
/// Handles:
/// - Dynamic Hold-to-Talk dictation shortcut (modifier chords, modifier+key, single modifier/F-key)
/// - Double-Tap hands-free lock toggle (press again to stop)
/// - Esc to cancel active dictation
/// - Optional Write Mode toggle shortcut (single press)
/// - Suspension while shortcut recorder popover is open
/// </summary>
public sealed class HotkeyChordMatcher
{
    private readonly object _sync = new();
    private readonly HashSet<int> _downVks = [];

    private HotkeyBinding _dictationBinding = HotkeyBinding.DefaultDictation();
    private HotkeyBinding? _writeModeBinding;
    private bool _suspended;

    private bool _dictationActive;
    private bool _writeModeActive;
    private bool _handsFreeLocked;
    private bool _shouldSuppressWinMenu;
    private readonly HashSet<int> _swallowedKeys = [];
    private DateTimeOffset _lastTapReleaseUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _chordPressUtc = DateTimeOffset.MinValue;

    public HotkeyBinding DictationBinding { get { lock (_sync) return _dictationBinding; } }
    public HotkeyBinding? WriteModeBinding { get { lock (_sync) return _writeModeBinding; } }
    public bool IsHandsFreeLocked { get { lock (_sync) return _handsFreeLocked; } }
    public bool IsSuspended { get { lock (_sync) return _suspended; } }

    public void UpdateBindings(HotkeyBinding dictationBinding, HotkeyBinding? writeModeBinding)
    {
        lock (_sync)
        {
            _dictationBinding = dictationBinding.IsValid() ? dictationBinding : HotkeyBinding.DefaultDictation();
            _writeModeBinding = writeModeBinding is { } wm && wm.IsValid() ? wm : null;
            _dictationActive = false;
            _writeModeActive = false;
            _shouldSuppressWinMenu = false;
            _swallowedKeys.Clear();
        }
    }

    public void SetSuspended(bool suspended)
    {
        lock (_sync)
        {
            _suspended = suspended;
            if (suspended)
            {
                _dictationActive = false;
                _writeModeActive = false;
                _downVks.Clear();
                _swallowedKeys.Clear();
            }
        }
    }

    public void ForceReleaseHandsFree()
    {
        lock (_sync) _handsFreeLocked = false;
    }

    public void ClearPressedKeys()
    {
        lock (_sync)
        {
            _downVks.Clear();
            _swallowedKeys.Clear();
            _dictationActive = false;
            _writeModeActive = false;
        }
    }

    public (List<HotkeyTriggerKind> Triggers, bool SuppressStartMenu, bool SwallowKey) ProcessKey(int vk, bool isDown, DateTimeOffset nowUtc)
    {
        var triggers = new List<HotkeyTriggerKind>(2);
        var suppressStart = false;
        var swallowKey = false;

        lock (_sync)
        {
            if (_suspended)
                return (triggers, false, false);

            var isWinKey = vk is HotkeyBinding.VkLWin or HotkeyBinding.VkRWin;

            // If this physical key-up belongs to a Win/non-mod key we swallowed on down, swallow the release too
            // so Chrome/Brave/Explorer never see a stray Win key-up that blurs focused text inputs!
            if (!isDown && _swallowedKeys.Remove(vk))
            {
                swallowKey = true;
                if (isWinKey) suppressStart = true;
            }

            if (isDown) _downVks.Add(vk);
            else _downVks.Remove(vk);

            // Escape cancels active hands-free or hold dictation
            if (isDown && vk == HotkeyBinding.VkEscape && (_handsFreeLocked || _dictationActive))
            {
                _handsFreeLocked = false;
                _dictationActive = false;
                triggers.Add(HotkeyTriggerKind.CancelPressed);
                return (triggers, false, false);
            }

            // Optional Write Mode switch shortcut (fires on press edge only)
            if (_writeModeBinding is not null && !_dictationActive)
            {
                var wmMatched = _writeModeBinding.MatchesPressed(_downVks);
                if (wmMatched && !_writeModeActive)
                {
                    _writeModeActive = true;
                    if (_writeModeBinding.ContainsWindowsKey())
                    {
                        suppressStart = true;
                        if (isDown && isWinKey) { _swallowedKeys.Add(vk); swallowKey = true; }
                    }
                    else if (isDown && !HotkeyBinding.IsModifierVk(vk))
                    {
                        _swallowedKeys.Add(vk);
                        swallowKey = true;
                    }
                    triggers.Add(HotkeyTriggerKind.WriteModeTogglePressed);
                }
                else if (!wmMatched && _writeModeActive)
                {
                    _writeModeActive = false;
                }
            }

            // Main Dictation shortcut
            var dictMatched = _dictationBinding.MatchesPressed(_downVks);

            if (dictMatched && !_dictationActive)
            {
                _dictationActive = true;
                _chordPressUtc = nowUtc;
                if (_dictationBinding.ContainsWindowsKey())
                {
                    suppressStart = true;
                    _shouldSuppressWinMenu = true;
                    // Swallow Win key inside WH_KEYBOARD_LL so Explorer / Chrome / Brave never blur focused inputs!
                    if (isDown && isWinKey)
                    {
                        _swallowedKeys.Add(vk);
                        swallowKey = true;
                    }
                }
                else if (isDown && !HotkeyBinding.IsModifierVk(vk))
                {
                    // Also swallow non-modifier chord key (e.g. 'K' in Ctrl+K) so it doesn't open browser search!
                    _swallowedKeys.Add(vk);
                    swallowKey = true;
                }

                if (_handsFreeLocked)
                {
                    _handsFreeLocked = false;
                    triggers.Add(HotkeyTriggerKind.HandsFreeStopped);
                }
                else if (nowUtc - _lastTapReleaseUtc <= TimeSpan.FromMilliseconds(360))
                {
                    _handsFreeLocked = true;
                    triggers.Add(HotkeyTriggerKind.HandsFreeStarted);
                }
                else
                {
                    triggers.Add(HotkeyTriggerKind.HoldPressed);
                }
            }
            else if (dictMatched && _dictationActive && isDown)
            {
                // Swallow auto-repeat presses of Win / non-modifier trigger key while held!
                if (isWinKey || !HotkeyBinding.IsModifierVk(vk))
                {
                    _swallowedKeys.Add(vk);
                    swallowKey = true;
                }
            }
            else if (!dictMatched && _dictationActive)
            {
                _dictationActive = false;
                if (_shouldSuppressWinMenu)
                {
                    suppressStart = true;
                    _shouldSuppressWinMenu = false;
                    if (!isDown && isWinKey)
                        swallowKey = true;
                }

                var heldMs = (nowUtc - _chordPressUtc).TotalMilliseconds;
                if (!_handsFreeLocked)
                {
                    if (heldMs < 260)
                        _lastTapReleaseUtc = nowUtc;
                    triggers.Add(HotkeyTriggerKind.HoldReleased);
                }
            }
        }

        return (triggers, suppressStart, swallowKey);
    }
}

/// <summary>
/// Pure state machine for the interactive Shortcut Recorder popover.
/// Guarantees chord latching so releasing a non-modifier key (e.g. 'M' in Ctrl+M) while Ctrl
/// is still held NEVER overwrites the captured shortcut back to Ctrl L.
/// </summary>
public sealed class ShortcutRecorderSession
{
    private readonly HashSet<int> _heldVks = [];
    private readonly HashSet<int> _gestureVks = [];
    private HotkeyBinding? _stagedBinding;
    private ShortcutConflictInfo? _stagedConflict;
    private bool _gestureLatched;

    public IReadOnlySet<int> HeldVks => _heldVks;
    public IReadOnlySet<int> GestureVks => _gestureVks;
    public HotkeyBinding? StagedBinding => _stagedBinding;
    public ShortcutConflictInfo? StagedConflict => _stagedConflict;
    public bool IsGestureLatched => _gestureLatched;

    public void Reset()
    {
        _heldVks.Clear();
        _gestureVks.Clear();
        _stagedBinding = null;
        _stagedConflict = null;
        _gestureLatched = false;
    }

    public void SetStaged(HotkeyBinding? binding)
    {
        _heldVks.Clear();
        _gestureVks.Clear();
        _stagedBinding = binding;
        _stagedConflict = binding is null ? null : ShortcutConflictDetector.Check(binding);
        _gestureLatched = binding is not null;
    }

    public void SetHoldingPreview(IEnumerable<int> heldVks)
    {
        _heldVks.Clear();
        _gestureVks.Clear();
        foreach (var vk in heldVks)
        {
            _heldVks.Add(vk);
            _gestureVks.Add(vk);
        }
        _stagedBinding = null;
        _stagedConflict = null;
        _gestureLatched = false;
    }

    public void OnKeyDown(int vk)
    {
        // Ignore key-repeat events for an already held key
        if (_heldVks.Contains(vk))
            return;

        if (_heldVks.Count == 0)
        {
            // Fresh gesture: clear prior valid/conflict result immediately
            _gestureVks.Clear();
            _stagedBinding = null;
            _stagedConflict = null;
            _gestureLatched = false;
        }

        _heldVks.Add(vk);
        _gestureVks.Add(vk);

        // Once a chord is latched, ignore stray trailing key downs until release
        if (_gestureLatched)
            return;

        var candidate = HotkeyBinding.FromRawPressed(_heldVks);
        var conflict = ShortcutConflictDetector.Check(candidate);
        if (conflict is not null)
        {
            _stagedBinding = candidate;
            _stagedConflict = conflict;
            _gestureLatched = true;
            return;
        }

        // If any non-modifier key was pressed (either alone like F13 or with modifiers like Ctrl+M), latch immediately!
        if (_heldVks.Any(k => !HotkeyBinding.IsModifierVk(k)))
        {
            if (candidate.IsValid())
            {
                _stagedBinding = candidate;
                _stagedConflict = null;
                _gestureLatched = true;
            }
        }
    }

    public void OnKeyUp(int vk)
    {
        _heldVks.Remove(vk);

        // CRITICAL: Never overwrite a latched multi-key chord when a key is released while Ctrl/Alt/Shift/Win is still held!
        if (_gestureLatched)
            return;

        // Only if the entire gesture consisted purely of modifier keys, commit when ALL keys have been released.
        if (_heldVks.Count == 0 && _gestureVks.Count > 0 && _gestureVks.All(HotkeyBinding.IsModifierVk))
        {
            var candidate = HotkeyBinding.FromRawPressed(_gestureVks);
            if (candidate.IsValid())
            {
                _stagedBinding = candidate;
                _stagedConflict = ShortcutConflictDetector.Check(candidate);
                _gestureLatched = true;
            }
        }
    }
}
