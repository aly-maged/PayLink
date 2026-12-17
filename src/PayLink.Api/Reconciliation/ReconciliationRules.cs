namespace PayLink.Api.Reconciliation;

public static class DifferenceType
{
    public const string SettledButFailed = "SETTLED_BUT_FAILED";
    public const string UnknownToPayLink = "UNKNOWN_TO_PAYLINK";
    public const string MissingFromFile = "MISSING_FROM_FILE";
    public const string AmountMismatch = "AMOUNT_MISMATCH";
    public const string StatusMismatch = "STATUS_MISMATCH";
}

public static class ReconciliationRules
{
    /// <summary>Differences between one settlement row and the PayLink payment with the same reference.</summary>
    public static IEnumerable<string> Compare(string fileStatus, decimal fileAmount, string? payLinkStatus, decimal? payLinkAmount)
    {
        if (payLinkStatus is null)
        {
            yield return DifferenceType.UnknownToPayLink;
            yield break;
        }

        if (fileAmount != payLinkAmount) yield return DifferenceType.AmountMismatch;

        // A refused payment goes FAILED and then REFUNDED in one transaction, so both mean "failed".
        var failed = payLinkStatus is "FAILED" or "REFUNDED" or "REJECTED";
        if (fileStatus == "SETTLED" && failed) yield return DifferenceType.SettledButFailed;
        else if (fileStatus == "SETTLED" && payLinkStatus != "COMPLETED") yield return DifferenceType.StatusMismatch;
        else if (fileStatus == "FAILED" && !failed) yield return DifferenceType.StatusMismatch;
    }
}
