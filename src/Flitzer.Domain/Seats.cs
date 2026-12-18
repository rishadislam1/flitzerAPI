namespace Flitzer.Domain;

/// <summary>
/// A workspace has five seats, the owner included. A member or a pending invitation holds one.
/// </summary>
public static class Seats
{
    public const int Limit = 5;

    /// <summary>The lowest free seat number, or null when all are taken.</summary>
    public static int? FirstFree(IEnumerable<int> taken)
    {
        var used = taken.ToHashSet();
        for (var seat = 1; seat <= Limit; seat++)
        {
            if (!used.Contains(seat))
            {
                return seat;
            }
        }

        return null;
    }
}
