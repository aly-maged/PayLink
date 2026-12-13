namespace PayLink.Api.Catalog;

/// <summary>One input a customer must provide for a service (meter number, phone number, ...).</summary>
public sealed record InputFieldDefinition(string Name, string Label, string Type, bool Required, string? Pattern);

public sealed record ServiceResponse(
    Guid Id,
    Guid BillerId,
    string Code,
    string Name,
    IReadOnlyList<InputFieldDefinition> InputFields,
    decimal MinAmount,
    decimal MaxAmount,
    string Status);

/// <summary>Admin view of a biller, including internal adapter key and disabled services.</summary>
public sealed record BillerResponse(
    Guid Id,
    string Code,
    string Name,
    string AdapterKey,
    string Status,
    IReadOnlyList<ServiceResponse> Services);

/// <summary>Customer view (FR-7): no internal adapter key, only active services.</summary>
public sealed record PublicServiceResponse(
    Guid Id,
    string Code,
    string Name,
    IReadOnlyList<InputFieldDefinition> InputFields,
    decimal MinAmount,
    decimal MaxAmount);

public sealed record PublicBillerResponse(Guid Id, string Code, string Name, IReadOnlyList<PublicServiceResponse> Services);

public sealed record CreateBillerRequest(string Code, string Name, string AdapterKey);
public sealed record UpdateBillerRequest(string Name, string AdapterKey);
public sealed record CreateServiceRequest(string Code, string Name, IReadOnlyList<InputFieldDefinition>? InputFields, decimal MinAmount, decimal MaxAmount);
public sealed record UpdateServiceRequest(string Name, IReadOnlyList<InputFieldDefinition>? InputFields, decimal MinAmount, decimal MaxAmount);

public static class CatalogMapping
{
    public static PublicBillerResponse ToPublic(this BillerResponse biller) => new(
        biller.Id,
        biller.Code,
        biller.Name,
        biller.Services
            .Where(s => s.Status == "ACTIVE")
            .Select(s => new PublicServiceResponse(s.Id, s.Code, s.Name, s.InputFields, s.MinAmount, s.MaxAmount))
            .ToList());
}
