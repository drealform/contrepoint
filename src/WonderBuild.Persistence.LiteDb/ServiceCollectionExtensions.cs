using System;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Architecture;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;

namespace WonderBuild.Persistence.LiteDb;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddLiteDbSessionRepository(this IServiceCollection services)
    {
        services.AddSingleton<ISessionRepository>(sp =>
        {
            var settingsMgr = sp.GetRequiredService<UserSettingsManager>();
            var settings = settingsMgr.Current;
            var dbPath = !string.IsNullOrWhiteSpace(settings.HistoryDatabasePath)
                ? settings.HistoryDatabasePath
                : Path.Combine(settingsMgr.AppFolder, "history.db");
            return LiteDbSessionRepository.OpenOrCreate(dbPath);
        });
        services.AddSingleton<IWorkspaceExclusionRepository>(sp => sp.GetRequiredService<ISessionRepository>());
        services.AddSingleton<IPlanRepository>(sp => sp.GetRequiredService<ISessionRepository>());
        // The architecture repository shares the session database (same LiteDatabase and lock); when the database could
        // not be opened and the session repository fell back to memory, architecture records live in memory too.
        services.AddSingleton<IWorkspaceArchitectureRepository>(sp => sp.GetRequiredService<ISessionRepository>() is LiteDbSessionRepository liteDb
            ? liteDb.ArchitectureRepository
            : new InMemoryWorkspaceArchitectureRepository());
        return services;
    }
}
