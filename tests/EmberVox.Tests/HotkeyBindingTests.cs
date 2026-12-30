using EmberVox.Platform.Abstractions;
using Xunit;

namespace EmberVox.Tests;

public class HotkeyBindingTests
{
    [Fact]
    public void DefaultDictation_IsCtrlWin_WithAnySideMatching()
    {
        var b = HotkeyBinding.DefaultDictation();
        Assert.True(b.IsValid());
        Assert.True(b.ContainsWindowsKey());
        Assert.Equal("Ctrl+Win", b.DisplayText());
        Assert.Equal(["Ctrl", "Win"], b.GetDisplayTokens().Select(t => t.Label).ToArray());

        Assert.True(b.MatchesPressed(new HashSet<int> { HotkeyBinding.VkLControl, HotkeyBinding.VkLWin }));
        Assert.True(b.MatchesPressed(new HashSet<int> { HotkeyBinding.VkRControl, HotkeyBinding.VkLWin }));
        Assert.True(b.MatchesPressed(new HashSet<int> { HotkeyBinding.VkLControl, HotkeyBinding.VkRWin }));
        Assert.False(b.MatchesPressed(new HashSet<int> { HotkeyBinding.VkLControl, HotkeyBinding.VkLWin, HotkeyBinding.VkLShift }));
    }

    [Fact]
    public void SingleSideSpecificModifier_PreservesSideTagAndMatchesExactKey()
    {
        var leftCtrl = HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl]);
        Assert.True(leftCtrl.IsValid());
        Assert.False(leftCtrl.AnySideModifiers);
        Assert.Equal("Left Ctrl", leftCtrl.DisplayText());
        Assert.Equal("L", leftCtrl.GetDisplayTokens().Single().SideTag);
        Assert.True(leftCtrl.MatchesPressed(new HashSet<int> { HotkeyBinding.VkLControl }));
        Assert.False(leftCtrl.MatchesPressed(new HashSet<int> { HotkeyBinding.VkRControl }));

        var rightAlt = HotkeyBinding.FromRawPressed([HotkeyBinding.VkRMenu]);
        Assert.Equal("Right Alt", rightAlt.DisplayText());
        Assert.Equal("R", rightAlt.GetDisplayTokens().Single().SideTag);
        Assert.True(rightAlt.MatchesPressed(new HashSet<int> { HotkeyBinding.VkRMenu }));
        Assert.False(rightAlt.MatchesPressed(new HashSet<int> { HotkeyBinding.VkLMenu }));
    }

    [Fact]
    public void ModifierPlusKey_AndFunctionKeys_WorkCorrectly()
    {
        var ctrlK = HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, 0x4B]);
        Assert.True(ctrlK.IsValid());
        Assert.Equal("Ctrl+K", ctrlK.DisplayText());
        Assert.True(ctrlK.MatchesPressed(new HashSet<int> { HotkeyBinding.VkRControl, 0x4B }));
        Assert.False(ctrlK.MatchesPressed(new HashSet<int> { HotkeyBinding.VkLControl, 0x4D }));

        var ctrlAltD = HotkeyBinding.FromRawPressed([0x44, HotkeyBinding.VkLMenu, HotkeyBinding.VkLControl]);
        Assert.Equal("Ctrl+Alt+D", ctrlAltD.DisplayText());

        var f13 = HotkeyBinding.FromRawPressed([0x7C]);
        Assert.True(f13.IsValid());
        Assert.Equal("F13", f13.DisplayText());
        Assert.True(f13.MatchesPressed(new HashSet<int> { 0x7C }));
    }

    [Fact]
    public void PlainLetterOrEscapeAlone_IsRejected()
    {
        Assert.False(HotkeyBinding.IsValidBinding([0x41]));
        Assert.False(HotkeyBinding.IsValidBinding([0x44]));
        Assert.False(HotkeyBinding.IsValidBinding([HotkeyBinding.VkEscape]));
        Assert.False(HotkeyBinding.IsValidBinding([HotkeyBinding.VkLControl, HotkeyBinding.VkEscape]));
    }

    [Fact]
    public void ChordMatcher_HoldDoubleTapCancelWriteToggleAndSuspend()
    {
        var matcher = new HotkeyChordMatcher();
        matcher.UpdateBindings(
            HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, 0x4B]), // Ctrl+K
            HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, 0x4D])); // Ctrl+M

        var t0 = DateTimeOffset.UtcNow;

        var (tr1, _, _) = matcher.ProcessKey(HotkeyBinding.VkLControl, true, t0);
        Assert.Empty(tr1);
        var (tr2, _, swallowKDown) = matcher.ProcessKey(0x4B, true, t0.AddMilliseconds(20));
        Assert.Equal([HotkeyTriggerKind.HoldPressed], tr2);
        Assert.True(swallowKDown);
        var (tr3, _, swallowKUp) = matcher.ProcessKey(0x4B, false, t0.AddMilliseconds(120));
        Assert.Equal([HotkeyTriggerKind.HoldReleased], tr3);
        Assert.True(swallowKUp);
        matcher.ProcessKey(HotkeyBinding.VkLControl, false, t0.AddMilliseconds(130));

        matcher.ProcessKey(HotkeyBinding.VkLControl, true, t0.AddMilliseconds(260));
        var (tr4, _, _) = matcher.ProcessKey(0x4B, true, t0.AddMilliseconds(280));
        Assert.Equal([HotkeyTriggerKind.HandsFreeStarted], tr4);
        Assert.True(matcher.IsHandsFreeLocked);

        var (tr5, _, _) = matcher.ProcessKey(HotkeyBinding.VkEscape, true, t0.AddMilliseconds(500));
        Assert.Equal([HotkeyTriggerKind.CancelPressed], tr5);
        Assert.False(matcher.IsHandsFreeLocked);

        matcher.ClearPressedKeys();
        matcher.ProcessKey(HotkeyBinding.VkLControl, true, t0.AddMilliseconds(700));
        var (tr6, _, swallowMDown) = matcher.ProcessKey(0x4D, true, t0.AddMilliseconds(720));
        Assert.Equal([HotkeyTriggerKind.WriteModeTogglePressed], tr6);
        Assert.True(swallowMDown);

        matcher.SetSuspended(true);
        var (tr7, _, _) = matcher.ProcessKey(HotkeyBinding.VkLControl, true, t0.AddMilliseconds(900));
        var (tr8, _, _) = matcher.ProcessKey(0x4B, true, t0.AddMilliseconds(910));
        Assert.Empty(tr7);
        Assert.Empty(tr8);
    }

    [Fact]
    public void ChordMatcher_CtrlWin_SwallowsWinKeyDownRepeatAndUp_ToPreventBrowserBlur()
    {
        var matcher = new HotkeyChordMatcher();
        var t0 = DateTimeOffset.UtcNow;

        var (_, suppressCtrl, swallowCtrl) = matcher.ProcessKey(HotkeyBinding.VkLControl, true, t0);
        Assert.False(suppressCtrl);
        Assert.False(swallowCtrl);

        var (downTriggers, suppressDown, swallowWinDown) = matcher.ProcessKey(HotkeyBinding.VkLWin, true, t0.AddMilliseconds(15));
        Assert.Equal([HotkeyTriggerKind.HoldPressed], downTriggers);
        Assert.True(suppressDown);
        Assert.True(swallowWinDown);

        // Auto-repeat while held must also stay swallowed!
        var (repTriggers, _, swallowWinRep) = matcher.ProcessKey(HotkeyBinding.VkLWin, true, t0.AddMilliseconds(250));
        Assert.Empty(repTriggers);
        Assert.True(swallowWinRep);

        // Key-up must also be swallowed so Explorer/Chrome/Brave never see stray Win key-up!
        var (upTriggers, suppressUp, swallowWinUp) = matcher.ProcessKey(HotkeyBinding.VkLWin, false, t0.AddMilliseconds(400));
        Assert.Equal([HotkeyTriggerKind.HoldReleased], upTriggers);
        Assert.True(suppressUp);
        Assert.True(swallowWinUp);
    }
}
