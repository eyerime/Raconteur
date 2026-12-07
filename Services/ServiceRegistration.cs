using Microsoft.Extensions.DependencyInjection;
using Raconteur.Services.Mock;

namespace Raconteur.Services;

public static class ServiceRegistration
{
    /// <summary>Mock data wiring. Segment 3 replaces the Mock* registrations with Supabase-backed ones.</summary>
    public static IServiceCollection AddRaconteurServices(this IServiceCollection services)
    {
        services.AddSingleton<MockStore>();
        services.AddSingleton<IChannelService, MockChannelService>();
        services.AddSingleton<IFeedService, MockFeedService>();
        services.AddSingleton<ICommentService, MockCommentService>();
        services.AddSingleton<IEpisodeStateService, MockEpisodeStateService>();
        services.AddSingleton<ISettingsService, MockSettingsService>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<INarratorService, NarratorService>();
        services.AddSingleton<IPlayerService, PlayerQueueService>();
        services.AddScoped<IDomInterop, DomInterop>();
        return services;
    }
}
