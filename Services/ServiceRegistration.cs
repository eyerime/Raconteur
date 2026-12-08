using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Raconteur.Services.Mock;
using Raconteur.Services.Supabase;

namespace Raconteur.Services;

public static class ServiceRegistration
{
    /// <summary>
    /// Registers Supabase-backed services when Supabase:Url and Supabase:AnonKey are configured
    /// in wwwroot/appsettings.json; otherwise falls back to the in-memory mock store.
    /// </summary>
    public static IServiceCollection AddRaconteurServices(this IServiceCollection services, IConfiguration configuration)
    {
        var supabase = configuration.GetSection("Supabase").Get<SupabaseOptions>() ?? new SupabaseOptions();
        services.AddSingleton(supabase);

        services.AddSingleton<IDomInterop, DomInterop>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<ISmartSettingsService, SmartSettingsService>();
        services.AddSingleton<IGeminiClient, GeminiClient>();
        services.AddSingleton<INarratorService, NarratorService>();
        services.AddSingleton<IHostDigestService, HostDigestService>();
        services.AddSingleton<IPlayerService, PlayerQueueService>();

        if (supabase.IsConfigured)
        {
            services.AddSingleton<SupabaseClient>();
            services.AddSingleton<IChannelService, SupabaseChannelService>();
            services.AddSingleton<SupabaseFeedService>();
            services.AddSingleton<IFeedService>(sp => sp.GetRequiredService<SupabaseFeedService>());
            services.AddSingleton<ICommentService, SupabaseCommentService>();
            services.AddSingleton<IEpisodeStateService, SupabaseEpisodeStateService>();
            services.AddSingleton<ISettingsService, SupabaseSettingsService>();
        }
        else
        {
            services.AddSingleton<MockStore>();
            services.AddSingleton<IChannelService, MockChannelService>();
            services.AddSingleton<IFeedService, MockFeedService>();
            services.AddSingleton<ICommentService, MockCommentService>();
            services.AddSingleton<IEpisodeStateService, MockEpisodeStateService>();
            services.AddSingleton<ISettingsService, MockSettingsService>();
        }

        return services;
    }
}
