using EmberVox.Platform.Abstractions;
using Xunit;

namespace EmberVox.Tests;

public class ShortcutConflictDetectorTests
{
    [Theory]
    [InlineData(0x4E, "Ctrl+N is New in every app.")]
    [InlineData(0x43, "Ctrl+C is Copy in every app.")]
    [InlineData(0x56, "Ctrl+V is Paste in every app.")]
    [InlineData(0x58, "Ctrl+X is Cut in every app.")]
    [InlineData(0x5A, "Ctrl+Z is Undo in every app.")]
    [InlineData(0x59, "Ctrl+Y is Redo in every app.")]
    [InlineData(0x41, "Ctrl+A is Select All in every app.")]
    [InlineData(0x53, "Ctrl+S is Save in every app.")]
    [InlineData(0x46, "Ctrl+F is Find in every app.")]
    [InlineData(0x57, "Ctrl+W is Close tab in every app.")]
    [InlineData(0x54, "Ctrl+T is New tab in every app.")]
    [InlineData(0x50, "Ctrl+P is Print in every app.")]
    public void ReservedCtrlShortcuts_ReportExactConflictMessage(int vk, string expectedMessage)
    {
        var binding = HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, vk]);
        var conflict = ShortcutConflictDetector.Check(binding);
        Assert.NotNull(conflict);
        Assert.Equal(expectedMessage, conflict.Message);
    }

    [Fact]
    public void AltF4_ReportsWindowsCloseConflict()
    {
        var binding = HotkeyBinding.FromRawPressed([HotkeyBinding.VkLMenu, 0x73]);
        var conflict = ShortcutConflictDetector.Check(binding);
        Assert.NotNull(conflict);
        Assert.Equal("Alt+F4 is Close window in Windows.", conflict.Message);
    }

    [Fact]
    public void SafeShortcuts_HaveNoConflict()
    {
        Assert.Null(ShortcutConflictDetector.Check(HotkeyBinding.DefaultDictation())); // Ctrl+Win
        Assert.Null(ShortcutConflictDetector.Check(HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, 0x4B]))); // Ctrl+K
        Assert.Null(ShortcutConflictDetector.Check(HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, 0x4D]))); // Ctrl+M
        Assert.Null(ShortcutConflictDetector.Check(HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, HotkeyBinding.VkLMenu, 0x44]))); // Ctrl+Alt+D
        Assert.Null(ShortcutConflictDetector.Check(HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, HotkeyBinding.VkLShift, 0x4E]))); // Ctrl+Shift+N
        Assert.Null(ShortcutConflictDetector.Check(HotkeyBinding.FromRawPressed([HotkeyBinding.VkRMenu]))); // Right Alt
    }
}
