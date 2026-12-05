using DynamicNetworkProj.Shared.Graph;
using Microsoft.Extensions.DependencyInjection;

namespace DynamicNetworkProj.Shared.ViewModels;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Model and ViewModel for the navigator.
    /// The map background is read-only, so one copy is shared. The graph and ViewModel are scoped:
    /// on the web each visitor (Blazor circuit) gets their own, so one person's closures never affect another's.
    /// In the MAUI app there is one scope per window.
    /// </summary>
    public static IServiceCollection AddCampusNavigator(this IServiceCollection services)
    {
        services.AddSingleton(_ => CampusMap.LoadEmbedded());
        services.AddScoped(_ => CampusGraph.LoadEmbedded());
        services.AddScoped(sp => new NavigatorViewModel(sp.GetRequiredService<CampusGraph>(), sp.GetRequiredService<CampusMap>()));
        return services;
    }
}
