using EmberVox.Core;
using Xunit;

namespace EmberVox.Tests;

public sealed class BluetoothWarmupFsmTests
{
    [Fact]
    public void FullBluetoothLifecycle_Warmup_Speak_Dropout_Recovery_StayingReady_Timeout()
    {
        var fsm = new BluetoothWarmupFsm(
            warmupSafetyFallback: TimeSpan.FromSeconds(3.5),
            stayingReadyDuration: TimeSpan.FromSeconds(30));

        var t0 = DateTimeOffset.UtcNow;

        // Cold Bluetooth enters WarmingUp
        Assert.Equal(BluetoothWarmupState.WarmingUp, fsm.OnDictationRequested(isBluetoothDevice: true, t0));

        // 1st non-zero frame is not enough yet
        fsm.OnAudioFrame(isBitZero: false, t0.AddMilliseconds(20));
        Assert.Equal(BluetoothWarmupState.WarmingUp, fsm.State);

        // 2nd consecutive non-zero frame completes warmup fast (40ms) -> Speaking
        fsm.OnAudioFrame(isBitZero: false, t0.AddMilliseconds(40));
        Assert.Equal(BluetoothWarmupState.Speaking, fsm.State);

        // 32 consecutive bit-zero frames (640ms) trigger PausedDropout
        for (int i = 0; i < 32; i++)
            fsm.OnAudioFrame(isBitZero: true, t0.AddMilliseconds(100 + 20 * i));
        Assert.Equal(BluetoothWarmupState.PausedDropout, fsm.State);

        // Recovery on 2 non-zero frames -> Speaking
        fsm.OnAudioFrame(isBitZero: false, t0.AddMilliseconds(800));
        fsm.OnAudioFrame(isBitZero: false, t0.AddMilliseconds(820));
        Assert.Equal(BluetoothWarmupState.Speaking, fsm.State);

        // Stop -> Finalizing -> StayingReady
        fsm.OnDictationStopped();
        Assert.Equal(BluetoothWarmupState.Finalizing, fsm.State);
        fsm.OnFinalizingComplete(t0.AddSeconds(5));
        Assert.Equal(BluetoothWarmupState.StayingReady, fsm.State);

        // Immediate repeat dictation within 30s -> instant Speaking (0ms warmup!)
        Assert.Equal(BluetoothWarmupState.Speaking, fsm.OnDictationRequested(isBluetoothDevice: true, t0.AddSeconds(12)));
        fsm.OnDictationStopped();
        fsm.OnFinalizingComplete(t0.AddSeconds(15));
        Assert.Equal(BluetoothWarmupState.StayingReady, fsm.State);

        // Before 30s expires -> does not close mic
        Assert.False(fsm.Tick(t0.AddSeconds(44)));
        Assert.Equal(BluetoothWarmupState.StayingReady, fsm.State);

        // At 30s -> returns true so mic handle closes and A2DP resumes
        Assert.True(fsm.Tick(t0.AddSeconds(46)));
        Assert.Equal(BluetoothWarmupState.Idle, fsm.State);
    }

    [Fact]
    public void WiredDevice_StartsSpeakingImmediately()
    {
        var fsm = new BluetoothWarmupFsm();
        Assert.Equal(BluetoothWarmupState.Speaking, fsm.OnDictationRequested(isBluetoothDevice: false, DateTimeOffset.UtcNow));
    }
}
