using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Security;

namespace PayLink.Api.Tests.Security;

public class TokenServiceTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static IConfiguration Config(string? secret) =>
        new ConfigurationBuilder().AddInMemoryCollection(secret is null ? [] : new Dictionary<string, string?> { ["Auth:JwtSecret"] = secret }).Build();

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (TokenService Service, Clock Clock) Create(string secret = "k-secret-k-secret-k-secret-k-secret-0123")
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        return (new TokenService(Config(secret), new Env("Production"), NullLogger<TokenService>.Instance, clock), clock);
    }

    [Fact]
    public void ValidToken_RoundTripsTheClaims()
    {
        var (service, _) = Create();
        var id = Guid.NewGuid();
        var claims = service.Validate(service.Issue(id, "ADMIN", 3).Token);
        Assert.NotNull(claims);
        Assert.Equal(id, claims!.UserId);
        Assert.Equal("ADMIN", claims.Role);
        Assert.Equal(3, claims.TokenVersion);
    }

    [Fact]
    public void TamperedPayload_IsRejected()
    {
        var (service, _) = Create();
        var id = Guid.NewGuid();
        var parts = service.Issue(id, "CUSTOMER", 0).Token.Split('.');
        var forged = B64(Encoding.UTF8.GetBytes($"{{\"sub\":\"{id}\",\"role\":\"ADMIN\",\"tv\":0,\"exp\":{DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 99999}}}"));
        Assert.Null(service.Validate($"{parts[0]}.{forged}.{parts[2]}"));
    }

    [Fact]
    public void AlgNone_WrongKey_AndExpiredTokens_AreRejected()
    {
        var (service, clock) = Create();
        var token = service.Issue(Guid.NewGuid(), "CUSTOMER", 0).Token;
        var parts = token.Split('.');
        Assert.Null(service.Validate($"{B64(Encoding.UTF8.GetBytes("{\"alg\":\"none\",\"typ\":\"JWT\"}"))}.{parts[1]}."));
        Assert.Null(Create("z-secret-z-secret-z-secret-z-secret-0123").Service.Validate(token));
        clock.Now = clock.Now.AddMinutes(61);
        Assert.Null(service.Validate(token));
    }

    [Fact]
    public void Garbage_IsRejected()
    {
        var (service, _) = Create();
        foreach (var bad in new[] { "", "abc", "a.b.c", new string('a', 5000) }) Assert.Null(service.Validate(bad));
        Assert.Null(service.Validate(null));
    }

    [Fact]
    public void MissingOrShortSecret_IsRefusedOutsideDevelopment()
    {
        Assert.Throws<InvalidOperationException>(() => new TokenService(Config(null), new Env("Production"), NullLogger<TokenService>.Instance));
        Assert.Throws<InvalidOperationException>(() => new TokenService(Config("short"), new Env("Production"), NullLogger<TokenService>.Instance));
        _ = new TokenService(Config(null), new Env("Development"), NullLogger<TokenService>.Instance); // random secret is allowed in Development
    }
}
