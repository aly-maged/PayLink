namespace PayLink.Api.Billers;

public static class BillerRegistration
{
    public static void AddBillers(this IServiceCollection services)
    {
        services.AddBiller<ElectroCoAdapter>("ElectroCo", "http://localhost:5200/electroco/");
        services.AddBiller<AquaCoAdapter>("AquaCo", "http://localhost:5200/aquaco/");
        services.AddBiller<TopUpNetAdapter>("TopUpNet", "http://localhost:5200/topupnet/");
        services.AddScoped<BillerAdapterFactory>();
    }

    /// <summary>Adding a biller: write an adapter, add one line above, add configuration and catalog rows.</summary>
    private static void AddBiller<TAdapter>(this IServiceCollection services, string name, string defaultUrl)
        where TAdapter : class, IBillerAdapter
    {
        // One HttpClient per biller, so a slow or broken biller does not block the others.
        services.AddHttpClient<TAdapter>((provider, client) =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            client.BaseAddress = new Uri(configuration[$"Billers:{name}:BaseUrl"] ?? defaultUrl);
            client.Timeout = TimeSpan.FromSeconds(configuration.GetValue("Billers:TimeoutSeconds", 10));
        });
        services.AddTransient<IBillerAdapter>(provider => provider.GetRequiredService<TAdapter>());
    }
}
