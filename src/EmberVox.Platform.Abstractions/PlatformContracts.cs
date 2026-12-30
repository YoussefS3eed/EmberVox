namespace EmberVox.Platform.Abstractions;

public enum HotkeyTriggerKind
{
    HoldPressed,
    HoldReleased,
    HandsFreeStarted,
    HandsFreeStopped,
    CancelPressed,
    WriteModeTogglePressed
}

public sealed class RawKeyEventArgs : EventArgs
{
    public RawKeyEventArgs(int vkCode, bool isDown, DateTimeOffset timestampUtc)
    {
        VkCode = vkCode;
        IsDown = isDown;
        TimestampUtc = timestampUtc;
    }

    public int VkCode { get; }
    public bool IsDown { get; }
    public DateTimeOffset TimestampUtc { get; }
}

public sealed class HotkeyEventArgs : EventArgs
{
    public HotkeyEventArgs(HotkeyTriggerKind kind, DateTimeOffset timestampUtc)
    {
        Kind = kind;
        TimestampUtc = timestampUtc;
    }

    public HotkeyTriggerKind Kind { get; }
    public DateTimeOffset TimestampUtc { get; }
}

public sealed record HotkeyRegistrationResult(bool Success, string? ErrorMessage = null);

public interface IGlobalHotkeyService : IDisposable
{
    event EventHandler<HotkeyEventArgs>? HotkeyTriggered;
    event EventHandler<RawKeyEventArgs>? RawKeyObserved;

    bool IsActive { get; }
    bool IsHandsFreeLocked { get; }
    HotkeyRegistrationResult Start();
    void Stop();
    void ForceReleaseHandsFree();
    void UpdateBindings(HotkeyBinding dictationBinding, HotkeyBinding? writeModeToggleBinding);
    void SetSuspended(bool suspended);
}

public enum TextInjectionMethod
{
    None,
    ClipboardPaste,
    UnicodeSendInput,
    ClipboardCopyOnly
}

public sealed record ActiveAppContext(
    string AppName,
    string? ProcessName,
    string? WindowTitle,
    bool IsTerminal,
    bool IsElevated = false);

public sealed record TextInjectionOptions(
    bool PreferUnicodeForShortText = true,
    int ShortTextThresholdChars = 60,
    int ClipboardRestoreDelayMs = 140);

public sealed record TextInjectionResult(
    bool Success,
    TextInjectionMethod Method,
    string? ErrorMessage = null);

public interface ITextInjectionService
{
    nint CaptureForegroundWindow();
    Task<TextInjectionResult> InjectTextAsync(string text, TextInjectionOptions? options = null, nint targetWindowHandle = 0, CancellationToken ct = default);
    ActiveAppContext? GetActiveApplicationContext();
}

public interface ISecretStore
{
    Task SetSecretAsync(string key, ReadOnlyMemory<byte> plaintext, CancellationToken ct = default);
    Task<byte[]?> GetSecretAsync(string key, CancellationToken ct = default);
    Task DeleteSecretAsync(string key, CancellationToken ct = default);
}

public enum PillPositionPreference
{
    BottomCenter,
    TopCenter
}

public interface IOverlayWindowAdapter
{
    void ConfigureAsNonActivatingFloatingPill(nint nativeWindowHandle);
    void ShowNonActivating(nint nativeWindowHandle, int x, int y, int width, int height);
    void HideOverlay(nint nativeWindowHandle);
    void PositionFloatingPill(nint nativeWindowHandle, PillPositionPreference preference);
}
