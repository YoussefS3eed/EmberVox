using EmberVox.Core;
using EmberVox.Platform.Abstractions;
using Xunit;

namespace EmberVox.Tests;

public class ShortcutRecorderSessionTests
{
    [Fact]
    public void ChordLatch_ReleasingLetterWhileCtrlHeld_DoesNotOverwriteToCtrlL()
    {
        var session = new ShortcutRecorderSession();

        // Hold Left Ctrl, press M -> latches Ctrl+M immediately
        session.OnKeyDown(HotkeyBinding.VkLControl);
        Assert.False(session.IsGestureLatched);
        session.OnKeyDown(0x4D); // M
        Assert.True(session.IsGestureLatched);
        Assert.Equal("Ctrl+M", session.StagedBinding!.DisplayText());

        // Release M while Ctrl is STILL held -> MUST stay Ctrl+M (never overwrite to Left Ctrl!)
        session.OnKeyUp(0x4D);
        Assert.True(session.IsGestureLatched);
        Assert.Equal("Ctrl+M", session.StagedBinding!.DisplayText());
        Assert.Null(session.StagedConflict);

        // Release Ctrl -> still latched cleanly as Ctrl+M
        session.OnKeyUp(HotkeyBinding.VkLControl);
        Assert.Equal("Ctrl+M", session.StagedBinding!.DisplayText());
    }

    [Fact]
    public void SingleModifierTap_CommitsSpecificSideOnRelease()
    {
        var session = new ShortcutRecorderSession();
        session.OnKeyDown(HotkeyBinding.VkRMenu); // Right Alt
        Assert.False(session.IsGestureLatched);

        session.OnKeyUp(HotkeyBinding.VkRMenu);
        Assert.True(session.IsGestureLatched);
        Assert.Equal("Right Alt", session.StagedBinding!.DisplayText());
        Assert.Equal("R", session.StagedBinding.GetDisplayTokens().Single().SideTag);
    }

    [Fact]
    public void FreshKeyDownAfterLatchedChord_StartsCleanNewCapture()
    {
        var session = new ShortcutRecorderSession();

        // First gesture: Ctrl+N (conflict)
        session.OnKeyDown(HotkeyBinding.VkLControl);
        session.OnKeyDown(0x4E); // N
        Assert.NotNull(session.StagedConflict);
        Assert.Equal("Ctrl+N is New in every app.", session.StagedConflict!.Message);
        session.OnKeyUp(0x4E);
        session.OnKeyUp(HotkeyBinding.VkLControl);

        // Second gesture: Ctrl+K (valid) clears conflict immediately!
        session.OnKeyDown(HotkeyBinding.VkLControl);
        Assert.Null(session.StagedConflict);
        Assert.False(session.IsGestureLatched);
        session.OnKeyDown(0x4B); // K
        Assert.True(session.IsGestureLatched);
        Assert.Null(session.StagedConflict);
        Assert.Equal("Ctrl+K", session.StagedBinding!.DisplayText());
    }

    [Theory]
    [InlineData(HotkeyBinding.VkPrintScreen, "Print Screen can't be used as a shortcut.")]
    [InlineData(HotkeyBinding.VkPause, "Pause/Break can't be used as a shortcut.")]
    [InlineData(HotkeyBinding.VkScroll, "Scroll Lock can't be used as a shortcut.")]
    [InlineData(HotkeyBinding.VkNumLock, "Num Lock can't be used as a shortcut.")]
    [InlineData(HotkeyBinding.VkCapsLock, "Caps Lock can't be used as a shortcut.")]
    public void DisallowedSystemKeys_AreRejectedWithClearConflictMessage(int vk, string expectedMessage)
    {
        Assert.False(HotkeyBinding.IsAllowedSingleKey(vk));
        Assert.False(HotkeyBinding.IsValidBinding([vk]));
        Assert.False(HotkeyBinding.IsValidBinding([HotkeyBinding.VkLControl, vk]));

        var session = new ShortcutRecorderSession();
        session.OnKeyDown(vk);
        Assert.True(session.IsGestureLatched);
        Assert.NotNull(session.StagedConflict);
        Assert.Equal(expectedMessage, session.StagedConflict!.Message);
    }

    [Fact]
    public void TryItTracker_TracksHoldAndDoubleTapCompletion()
    {
        var tracker = new ShortcutTryItTracker();
        Assert.False(tracker.IsActive);
        Assert.False(tracker.RecordHold());

        tracker.Arm();
        Assert.True(tracker.IsActive);
        Assert.False(tracker.HoldCompleted);
        Assert.False(tracker.DoubleTapCompleted);
        Assert.False(tracker.IsAllComplete);

        Assert.True(tracker.RecordHold());
        Assert.False(tracker.RecordHold()); // idempotent
        Assert.True(tracker.HoldCompleted);
        Assert.False(tracker.IsAllComplete);

        Assert.True(tracker.RecordDoubleTap());
        Assert.True(tracker.DoubleTapCompleted);
        Assert.True(tracker.IsAllComplete);

        tracker.Reset();
        Assert.False(tracker.IsActive);
        Assert.False(tracker.HoldCompleted);
        Assert.False(tracker.DoubleTapCompleted);
    }
}
