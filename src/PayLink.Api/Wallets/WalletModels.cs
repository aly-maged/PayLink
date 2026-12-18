namespace PayLink.Api.Wallets;

public sealed record TopUpRequest(decimal Amount, string Method, Guid? AgentId);
public sealed record TopUpResponse(Guid LedgerEntryId, Guid WalletId, decimal Amount, string Currency, decimal AvailableBalance, decimal HeldBalance, string Type);
public sealed record WalletBalanceResponse(Guid WalletId, Guid? UserId, string Currency, decimal AvailableBalance, decimal HeldBalance);
public sealed record LedgerEntryResponse(Guid Id, string Type, string Bucket, decimal Amount, string Reason, DateTimeOffset CreatedAt);
