using EmberVox.Core;
using EmberVox.STT.Abstractions;
using Xunit;

namespace EmberVox.Tests;

public sealed class ContextVocabTests
{
    private static readonly List<VocabEntry> BausEntries =
    [
        new VocabEntry(
            Id: "1",
            ShouldBe: "BAUS",
            HeardAs:
            [
                new HeardAsEntry("boss", VocabMatchMode.WhenItFits),
                new HeardAsEntry("pause", VocabMatchMode.WhenItFits),
                new HeardAsEntry("paws", VocabMatchMode.Always)
            ],
            Note: "Our repo, business-analytics-ui-service")
    ];

    [Fact]
    public void AlwaysRule_ReplacesUnconditionally()
    {
        var output = DeterministicContextVocabProcessor.Apply("Check the paws service logs", BausEntries);
        Assert.Equal("Check the BAUS service logs", output);
    }

    [Fact]
    public void WhenItFits_KeepsOrdinaryBossAndPause_ReplacesRepoContext()
    {
        var ordinaryBoss = DeterministicContextVocabProcessor.Apply("The boss wants the report tomorrow.", BausEntries);
        Assert.Equal("The boss wants the report tomorrow.", ordinaryBoss);

        var mixedPause = DeterministicContextVocabProcessor.Apply(
            "Let's pause all this work until we get approval on the pause PR first.",
            BausEntries);
        Assert.Equal("Let's pause all this work until we get approval on the BAUS PR first.", mixedPause);
    }
}
