namespace EmberVox.Core;

/// <summary>
/// Tracks the post-save live verification strip under Settings -> Dictation -> Shortcut:
/// "Saved. Try it now: hold it, then double-tap it." with [Hold ✓] and [Double-tap ✓] pills.
/// </summary>
public sealed class ShortcutTryItTracker
{
    public bool IsActive { get; private set; }
    public bool HoldCompleted { get; private set; }
    public bool DoubleTapCompleted { get; private set; }
    public bool IsAllComplete => IsActive && HoldCompleted && DoubleTapCompleted;

    public void Arm()
    {
        IsActive = true;
        HoldCompleted = false;
        DoubleTapCompleted = false;
    }

    public bool RecordHold()
    {
        if (!IsActive || HoldCompleted) return false;
        HoldCompleted = true;
        return true;
    }

    public bool RecordDoubleTap()
    {
        if (!IsActive || DoubleTapCompleted) return false;
        DoubleTapCompleted = true;
        return true;
    }

    public void Reset()
    {
        IsActive = false;
        HoldCompleted = false;
        DoubleTapCompleted = false;
    }
}
