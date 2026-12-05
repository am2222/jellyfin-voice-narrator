using Jellyfin.Plugin.VoiceNarrator.Music;
using Xunit;

namespace Jellyfin.Plugin.VoiceNarrator.Tests;

public class CreditsMusicTests
{
    // Quarter-second levels: dialogue jumps between words and pauses, music drifts slowly.
    private static IEnumerable<double> Dialogue(int frames) => Enumerable.Range(0, frames).Select(i => i % 4 == 0 ? -55.0 : -30.0 - (i % 3 * 4));

    private static IEnumerable<double> Music(int frames) => Enumerable.Range(0, frames).Select(i => -35.0 + (2 * Math.Sin(i / 20.0)));

    private static IEnumerable<double> Silence(int frames) => Enumerable.Repeat(-90.0, frames);

    [Fact]
    public void FindsTheMusicAfterTheDialogue()
    {
        // 4 min of dialogue, then 2 min of credits music, then 1 min of silence.
        var levels = Dialogue(960).Concat(Music(480)).Concat(Silence(240)).ToList();
        var at = CreditsMusic.Pick(levels);
        Assert.NotNull(at);
        Assert.InRange(at!.Value, 240, 300);
    }

    [Fact]
    public void AllDialogue_FindsNothing() => Assert.Null(CreditsMusic.Pick(Dialogue(2400).ToList()));

    [Fact]
    public void SilentCredits_FindsNothing()
        => Assert.Null(CreditsMusic.Pick(Dialogue(1200).Concat(Silence(1200)).ToList()));

    [Fact]
    public void TooShort_FindsNothing() => Assert.Null(CreditsMusic.Pick(Music(100).ToList()));
}
