namespace PayLink.Api.Billers;

/// <summary>
/// ElectroCo v2 counts money in whole piasters (1 EGP = 100 piasters). PayLink keeps decimal EGP everywhere else,
/// so this conversion lives here, inside the ElectroCo integration. Decimal arithmetic only; never double or float.
/// </summary>
public static class ElectroCoMoney
{
    private const decimal PiastersPerPound = 100m;
    private static readonly decimal MaxPounds = long.MaxValue / PiastersPerPound;

    /// <summary>Exact conversion. Throws for negative amounts, more than two decimals, or a value beyond Int64 piasters.</summary>
    public static long ToPiasters(decimal egp)
    {
        if (egp < 0)
            throw new ArgumentOutOfRangeException(nameof(egp), egp, "An amount cannot be negative.");
        if (egp > MaxPounds)
            throw new ArgumentOutOfRangeException(nameof(egp), egp, "The amount is too large to express in piasters.");

        var piasters = egp * PiastersPerPound;
        if (piasters != decimal.Truncate(piasters))
            throw new ArgumentException($"{egp} EGP has more than two decimal places and cannot be sent as whole piasters.", nameof(egp));

        return (long)piasters;
    }

    /// <summary>Piasters from ElectroCo back to EGP with two decimals. A negative value is not a valid reply.</summary>
    public static decimal FromPiasters(long piasters)
    {
        if (piasters < 0)
            throw new FormatException($"ElectroCo returned a negative amount ({piasters} piasters).");

        return (decimal)piasters / PiastersPerPound + 0.00m;
    }
}
