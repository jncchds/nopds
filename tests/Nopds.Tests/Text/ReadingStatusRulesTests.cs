using Nopds.Domain.Entities;
using static Nopds.Domain.Entities.ReadingStatus;

namespace Nopds.Tests.Text;

public class ReadingStatusRulesTests
{
    private static ReadingMove Web(double? known, double progress, bool end = false) => new(known, known >= 0.999, progress, end, SamePlace: false);

    private static ReadingMove Koreader(double? known, double progress) =>
        new(known, known >= 0.999, progress, progress >= 0.999, SamePlace: known == progress, FromKoreader: true);

    [Theory]
    [InlineData(None)]
    [InlineData(WantToRead)]
    public void Reading_starts_with_the_first_position(ReadingStatus status)
    {
        Assert.Equal((Reading, false), ReadingStatusRules.After(status, true, Web(null, 0.01)));
        Assert.Equal((Reading, false), ReadingStatusRules.After(status, true, Koreader(null, 0.01)));
        Assert.Equal((Finished, false), ReadingStatusRules.After(status, true, Koreader(null, 1)));
    }

    [Theory]
    [InlineData(None)]
    [InlineData(WantToRead)]
    [InlineData(Finished)]
    public void A_choice_by_hand_outlives_old_positions(ReadingStatus chosen)
    {
        // The same place again, as often as KOReader likes.
        Assert.Equal((chosen, true), ReadingStatusRules.After(chosen, true, Koreader(0.4, 0.4)));

        // Another place: only where that device is, ahead or behind. The next move from there is reading.
        Assert.Equal((chosen, false), ReadingStatusRules.After(chosen, true, Koreader(0.4, 0.6)));
        Assert.Equal((chosen, false), ReadingStatusRules.After(chosen, true, Koreader(0.4, 0.2)));
        Assert.Equal((chosen, false), ReadingStatusRules.After(chosen, false, Koreader(0.6, 0.6)));
        Assert.Equal((Reading, false), ReadingStatusRules.After(chosen, false, Koreader(0.6, 0.61)));

        // A web page turn counts at once, unless it was made before the choice or goes back.
        Assert.Equal((Reading, false), ReadingStatusRules.After(chosen, true, Web(0.4, 0.41)));
        Assert.Equal((chosen, true), ReadingStatusRules.After(chosen, true, Web(0.4, 0.41) with { BeforeStatus = true }));
        Assert.Equal((chosen, true), ReadingStatusRules.After(chosen, true, Web(0.4, 0.1)));
    }

    [Fact]
    public void The_end_finishes_a_book_once()
    {
        Assert.Equal((Finished, false), ReadingStatusRules.After(Reading, true, Koreader(0.4, 1)));
        Assert.Equal((Finished, false), ReadingStatusRules.After(Reading, false, Web(0.98, 0.997, end: true)));

        // Planned or started again after the end: the old end changes nothing, reading on does.
        Assert.Equal((WantToRead, true), ReadingStatusRules.After(WantToRead, true, Koreader(1, 1)));
        Assert.Equal((Reading, true), ReadingStatusRules.After(Reading, true, Web(1, 1, end: true)));
        Assert.Equal((Reading, false), ReadingStatusRules.After(Reading, true, Web(1, 0.01)));
        Assert.Equal((Finished, true), ReadingStatusRules.After(Finished, true, Koreader(null, 0.7) with { BeforeStatus = true }));
        Assert.Equal((Finished, false), ReadingStatusRules.After(Finished, true, Koreader(null, 0.7)));
    }

    [Fact]
    public void Leafing_back_from_the_end_is_not_reading_again()
    {
        var back = Web(1, 0.95) with { SameReader = true };
        Assert.Equal((Finished, false), ReadingStatusRules.After(Finished, false, back));
        Assert.Equal((Finished, false), ReadingStatusRules.After(Finished, false, Web(0.95, 0.96) with { SameReader = true }));
        Assert.Equal((Finished, false), ReadingStatusRules.After(Finished, false, Web(1, 0.02)));
        Assert.Equal((Reading, false), ReadingStatusRules.After(Finished, false, Web(0.02, 0.03)));
    }
}
