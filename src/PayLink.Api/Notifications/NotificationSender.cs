using System.Net.Http.Json;

namespace PayLink.Api.Notifications;

public sealed record NotificationMessage(Guid Id, string Channel, Guid UserId, string? PhoneNumber, string Text);

public interface INotificationSender
{
    /// <summary>Throws if the provider did not accept the message.</summary>
    Task SendAsync(NotificationMessage message, CancellationToken ct);
}

/// <summary>SMS and push providers over HTTP: <c>POST {base}/sms</c> and <c>POST {base}/push</c>.</summary>
public sealed class HttpNotificationSender(HttpClient http) : INotificationSender
{
    public async Task SendAsync(NotificationMessage message, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(message.Channel.ToLowerInvariant(), message, ct);
        response.EnsureSuccessStatusCode();
    }
}
