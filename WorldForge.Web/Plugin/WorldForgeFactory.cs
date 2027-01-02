using WorldForge.Web.Workspaces;
using AethericForge.Runtime.Abstractions.Interfaces.Institutions;
using AethericForge.Runtime.Abstractions.Interfaces.Institutions.Plugins;
using AethericForge.Runtime.Institutions.Abstractions.Builders;
using AethericForge.Runtime.Institutions.Abstractions.Models;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using AethericForge.Runtime.Models.Institutions;
using Forge.Primitives.MongoDb;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using WorldForge.Web.Domain;
using WorldForge.Web.Persistence;

[assembly: InstitutionPluginPackage(typeof(WorldForge.Web.Plugin.WorldForgePackage))]

namespace WorldForge.Web.Plugin;

public interface IWorldForge : IInstitution
{
    IWorldCatalogue Worlds { get; }
}

public sealed class WorldForgeInstitution(IInstitutionContext context, IWorldCatalogue worlds)
    : InstitutionBase(context), IWorldForge
{
    public IWorldCatalogue Worlds { get; } = worlds;
}

public sealed class WorldForgePackage : IInstitutionPluginPackage
{
    public IReadOnlyCollection<IInstitutionFactory> GetFactories() => [new WorldForgeFactory()];
}

public sealed class WorldForgeFactory : IInstitutionFactory, IInstitutionQueries
{
    private static readonly CapabilityDefinition Catalogue =
        new("worlds", "List world identifiers, names and lifecycle phases.");

    public IReadOnlyCollection<InstitutionQuery> Queries { get; } =
    [
        new(new("world-forge", Catalogue, OperationKind.Query, [],
            new("WorldSummary", [new("id", FieldType.String), new("name", FieldType.String),
                new("phase", FieldType.String)], Many: true),
            "WorldForge.Read", "World", "Lists only worlds covered by current Reader grants.", CanListAsync),
            async (services, request, ct) =>
        {
            var worlds = await Invocation(services, request).ListAsync(ct);
            // Only catalogue metadata is shared. Never serialize founder identities or Genesis material.
            return worlds.Select(w => new { id = w.Id, name = w.Name, phase = w.Phase.ToString() }).ToArray();
        }),
        .. GenesisQueries.All
    ];

    public IReadOnlyCollection<InstitutionCommand> Commands => GenesisCommands.All;

    static async Task<bool> CanListAsync(IServiceProvider services, CapabilityRequest request, CancellationToken ct)
    {
        if (request.Permission != "WorldForge.Read" || request.Institution != "world-forge"
            || request.Capability != "world-forge.worlds" || request.Kind != OperationKind.Query) return false;
        return await HasReaderAsync(services, request, ct);
    }

    internal static async Task<bool> HasReaderAsync(IServiceProvider services, CapabilityRequest request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        return (await Invocation(services, request).Scope(timeout.Token)).Any;
    }

    internal static WorldAccess Invocation(IServiceProvider services, CapabilityRequest request) =>
        WorldAccess.ForInvocation(services.GetRequiredService<IWorldCatalogue>(),
            services.GetRequiredService<IWorldPermissions>(), request);

    public Type ContractType => typeof(IWorldForge);
    public IInstitutionTemplate Template { get; } = BuildTemplate();

    static IInstitutionTemplate BuildTemplate()
    {
        var builder = InstitutionTemplateBuilder.Create()
            .WithDescriptor("World Forge", new Version(0, 1, 0), "Collaborative creation and stewardship of persistent fictional worlds.")
            .AddCapability(Catalogue);
        foreach (var query in GenesisQueries.All) builder.AddCapability(query.Contract.Definition);
        foreach (var command in GenesisCommands.All) builder.AddCapability(command.Contract.Definition);
        return builder
            .AddResource(new ResourceDefinition("World Forge storage", "knowledge", "World identities, founding premises and provenance."))
            .Build();
    }
    public IInstitutionManifest Manifest => Template.Descriptor;

    public void ConfigureWebServices(IServiceCollection services, IConfiguration configuration,
        Func<IServiceProvider, IInstitution?> parent)
    {
        var options = configuration.GetSection("WorldForge:MongoDb").Get<MongoOptions>();
        if (options is null || string.IsNullOrWhiteSpace(options.Host) || string.IsNullOrWhiteSpace(options.DatabaseName)
            || string.IsNullOrWhiteSpace(options.Username) || string.IsNullOrWhiteSpace(options.Password)
            || options.Host.Contains('@') || options.Host.Contains('/') || options.Port is < 1 or > 65535)
            throw new InvalidOperationException("World Forge requires its own scoped MongoDb host, database, username and password.");
        services.AddKeyedSingleton<IMongoClient>("WorldForge", (_, _) => new MongoClient(options.ToConnectionString()));
        services.AddKeyedSingleton<IMongoDatabase>("WorldForge", (sp, _) =>
            sp.GetRequiredKeyedService<IMongoClient>("WorldForge").GetDatabase(options.DatabaseName));
        services.AddSingleton<IWorldPermissions>(sp => sp.GetRequiredService<WorldGrantStore>());
        services.AddScoped(sp => BrowserAccess.Create(sp));
        services.AddScoped<GenesisWorkspace>();
        services.AddScoped<ICreativeWorkspaceFactory>(sp => sp.GetRequiredService<GenesisWorkspace>());
        services.AddScoped<WorldGrantAdministration>();
        services.AddSingleton(sp => new WorldGrantStore(sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge"),
            sp.GetRequiredService<TimeProvider>()));
        services.AddKeyedSingleton<Func<Guid, string, string?, CancellationToken, Task<bool>>>(
            "WorldForge.Allows", (sp, _) => sp.GetRequiredService<WorldGrantStore>().AllowsAsync);
        services.AddSingleton<IWorldCatalogue>(sp =>
            new MongoWorldCatalogue(sp.GetRequiredKeyedService<IMongoDatabase>("WorldForge")));
        services.AddKeyedSingleton<IWorldForge>("WorldForge", (sp, _) =>
            parent(sp) is { } owner ? owner.Resolve<IWorldForge>() : New(sp, null));
    }

    public IInstitution Create(IInstitution parent, IServiceProvider services) => New(services, parent);
    private IWorldForge New(IServiceProvider services, IInstitution? parent) =>
        new WorldForgeInstitution(new InstitutionContext(Template, services, parent),
            services.GetRequiredService<IWorldCatalogue>());
}
