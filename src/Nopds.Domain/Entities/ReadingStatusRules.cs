namespace Nopds.Domain.Entities;

/// <summary>A position a reader reported, compared with the newest one known before it.</summary>
/// <param name="Known">Fraction read, as known before; null when there was no position.</param>
/// <param name="KnownEnd">The known position was the end of the book.</param>
/// <param name="AtEnd">The new position is the end of the book.</param>
/// <param name="SamePlace">The known position, sent once more.</param>
/// <param name="FromKoreader">KOReader says where the device is, not when it got there; the web reader reports page turns.</param>
/// <param name="SameReader">The known position came from the same open web reader.</param>
/// <param name="BeforeStatus">The page was turned before the status was chosen by hand, and arrived late.</param>
public readonly record struct ReadingMove(
    double? Known, bool KnownEnd, double Progress, bool AtEnd, bool SamePlace, bool FromKoreader = false, bool SameReader = false, bool BeforeStatus = false);

/// <summary>
/// How reading changes a book's status:
/// <list type="bullet">
/// <item>Reading on makes a book with any other status "reading": a first position, or one further than the last known.</item>
/// <item>Reaching the end makes it "finished", unless the end was already known when the status was chosen.</item>
/// <item>The same position again, one further back, or one from before the choice changes nothing.</item>
/// <item>KOReader's first position after a choice by hand only tells where that device is, because it may be old;
/// moving on from there counts. Exceptions: the end of the book, and the first position ever of a book that isn't finished.</item>
/// <item>Leafing about in the web reader that finished the book leaves it finished.</item>
/// </list>
/// Opening and downloading are not reading and never get here.
/// </summary>
public static class ReadingStatusRules
{
    private const double Step = 0.00005;

    public static (ReadingStatus Status, bool ByHand) After(ReadingStatus status, bool byHand, ReadingMove move)
    {
        if (move.SamePlace || (byHand && move.BeforeStatus))
        {
            return (status, byHand);
        }

        if (move.AtEnd)
        {
            return move.KnownEnd ? (status, byHand) : (ReadingStatus.Finished, false);
        }

        if (status == ReadingStatus.Reading)
        {
            return (status, false);
        }

        if (status == ReadingStatus.Finished && !byHand && move.SameReader)
        {
            return (status, false);
        }

        if (move.FromKoreader && byHand && (move.Known is not null || status == ReadingStatus.Finished))
        {
            return (status, false);
        }

        return move.Known is not { } known || move.Progress > known + Step ? (ReadingStatus.Reading, false) : (status, byHand);
    }

    public static bool SameProgress(double a, double b) => Math.Abs(a - b) <= Step;
}
