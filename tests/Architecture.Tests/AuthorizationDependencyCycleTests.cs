using System.Reflection;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Issue 0092 (authorization.md 3.4): Authorization reads Identity and Storage through <c>IIdentityQueries</c> and <c>IStorageQueries</c>, so neither
/// implementation may depend, directly or through the constructors of the services it receives, on the Authorization facades
/// (<c>IAuthorizationService</c>, <c>IAuthorizationQueries</c>): that would be a constructor cycle in the container.
/// </summary>
public class AuthorizationDependencyCycleTests
{
    private static readonly Type[] Facades = [typeof(IAuthorizationService), typeof(IAuthorizationQueries)];

    private static readonly Lazy<Type[]> ProductionTypes = new(() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "DeviceCloud.*.dll")
            .Where(f => !Path.GetFileName(f).Contains("Tests", StringComparison.Ordinal))
            .Select(f => Assembly.Load(AssemblyName.GetAssemblyName(f)))
            .SelectMany(a =>
            {
                try { return a.GetTypes(); }
                catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); }
            })
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .ToArray());

    private static IEnumerable<Type> Implementations(Type port) => ProductionTypes.Value.Where(t => port.IsAssignableFrom(t));

    private static Type[] ConstructorDependencies(Type type) =>
        type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .SelectMany(c => c.GetParameters().Select(p => p.ParameterType)).Distinct().ToArray();

    /// <summary>Breadth-first walk over constructor parameters, resolving each interface to its production implementations. Returns the path that reaches a facade, or null.</summary>
    private static string? PathToFacade(Type root)
    {
        var seen = new HashSet<Type> { root };
        var queue = new Queue<(Type Type, string Path)>();
        queue.Enqueue((root, root.Name));
        while (queue.Count > 0)
        {
            var (type, path) = queue.Dequeue();
            foreach (var dependency in ConstructorDependencies(type))
            {
                if (Facades.Any(f => f.IsAssignableFrom(dependency)))
                {
                    return $"{path} -> {dependency.Name}";
                }

                var candidates = dependency.IsInterface ? Implementations(dependency).ToArray() : dependency.IsClass ? [dependency] : [];
                foreach (var candidate in candidates.Where(seen.Add))
                {
                    queue.Enqueue((candidate, $"{path} -> {candidate.Name}"));
                }
            }
        }

        return null;
    }

    [Theory]
    [InlineData(typeof(IIdentityQueries))]
    [InlineData(typeof(IStorageQueries))]
    public void The_implementations_of_the_queries_do_not_depend_on_the_Authorization_facades(Type port)
    {
        var implementations = Implementations(port).ToArray();

        Assert.NotEmpty(implementations); // guards the rule: it would pass for the wrong reason if the scan found nothing
        Assert.All(implementations, implementation => Assert.True(PathToFacade(implementation) is null, $"{implementation.Name}: {PathToFacade(implementation)}"));
    }

    [Fact]
    public void The_walk_detects_a_facade_dependency_direct_or_through_another_service()
    {
        Assert.NotNull(PathToFacade(typeof(DependsOnFacade)));
        Assert.NotNull(PathToFacade(typeof(DependsOnFacadeThroughAnother)));
        Assert.Null(PathToFacade(typeof(DependsOnNothing)));
    }

    private sealed class DependsOnNothing;

    private sealed class DependsOnFacade(IAuthorizationService service)
    {
        public IAuthorizationService Service { get; } = service;
    }

    private sealed class DependsOnFacadeThroughAnother(DependsOnFacade other)
    {
        public DependsOnFacade Other { get; } = other;
    }
}
