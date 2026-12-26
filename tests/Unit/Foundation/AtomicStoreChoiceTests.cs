using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation;

/// <summary>Tests the rule that chooses the lock store. <c>LockStoreChoiceTests</c> tests which stores the packages offer.</summary>
public sealed class AtomicStoreChoiceTests
{
    [Fact]
    public void TheLowestOrderThatReachesFarEnoughWins()
    {
        Offer[] offers = [new("late", 5, StoreReach.Everywhere), new("near", 1, StoreReach.Process), new("shared", 3, StoreReach.Everywhere)];

        Assert.Equal("near", Choose(offers));
        Assert.Equal("near", Choose(offers, StoreReach.Process));
        Assert.Equal("shared", Choose(offers, StoreReach.Machine));
        Assert.Equal("shared", Choose(offers, StoreReach.Process, StoreReach.Everywhere, StoreReach.Machine));
    }

    [Fact]
    public void AStoreThatIsNotConfiguredIsNeverChosen() =>
        Assert.Equal("memory", Choose([new("redis", 1, null), new("memory", 6, StoreReach.Process)], StoreReach.Everywhere));

    [Fact]
    public void WhenNoStoreReachesFarEnoughTheWidestOneIsUsed() =>
        Assert.Equal("file", Choose(
            [new("memory", 1, StoreReach.Process), new("file", 2, StoreReach.Machine)], StoreReach.Everywhere));

    [Fact]
    public void AStoreOfTheApplicationWinsInEitherOrderOfRegistration()
    {
        var own = Store(StoreReach.Process);
        var candidate = new AtomicStoreCandidate("shared", 1, _ => StoreReach.Everywhere, _ => Store(StoreReach.Everywhere));
        using var before = new ServiceCollection().AddSingleton<IAtomicStore>(own).AddAtomicStore(candidate).BuildServiceProvider();
        using var after = new ServiceCollection().AddAtomicStore(candidate).AddSingleton<IAtomicStore>(own).BuildServiceProvider();

        Assert.Same(own, before.GetRequiredService<IAtomicStore>());
        Assert.Same(own, after.GetRequiredService<IAtomicStore>());
    }

    [Fact]
    public void AnApplicationWithoutAConfiguredStoreGetsAnError()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Choose([new("redis", 1, null)]));
        Assert.Equal("No package offers a lock store for this application.", error.Message);
    }

    [Fact]
    public void EveryQueueConnectionAsksForItsOwnReach()
    {
        var services = new ServiceCollection();
        new QueueServiceProvider().Register(services);
        services.AddSingleton(new QueueConnection("orders", new FakeQueueDriver { Reach = StoreReach.Everywhere }));
        services.AddSingleton<IQueueBackend>(new FileBackend());
        using var provider = services.BuildServiceProvider();

        var needs = provider.GetServices<IAtomicStoreNeeds>().SelectMany(needs => needs.Find(provider));

        Assert.Equal(
            [
                new("The queue connection 'sync'", StoreReach.Process),
                new("The queue connection 'null'", StoreReach.Process),
                new("The queue connection 'orders'", StoreReach.Everywhere),
                new("The queue connection 'file'", StoreReach.Machine),
            ],
            needs);
    }

    [Fact]
    public void AFeatureIsRefusedOnlyWhenTheStoreReachesLess()
    {
        const string Feature = "The task 'reports' uses OnOneServer";
        const string Fix = "Install Larasharp.Queue.Database, or set CACHE_STORE to a shared cache store.";

        Store(StoreReach.Machine).RequireReach(Feature, StoreReach.Machine);
        Store(StoreReach.Everywhere).RequireReach(Feature, StoreReach.Machine);
        var process = Assert.Throws<InvalidOperationException>(() =>
            Store(StoreReach.Process).RequireReach(Feature, StoreReach.Machine));
        var machine = Assert.Throws<InvalidOperationException>(() =>
            Store(StoreReach.Machine).RequireReach(Feature, StoreReach.Everywhere));

        Assert.Equal($"{Feature}, but the lock store reaches only this process. {Fix}", process.Message);
        Assert.Equal($"{Feature}, but the lock store reaches only this machine. {Fix}", machine.Message);
    }

    private static string Choose(Offer[] offers, params StoreReach[] needed)
    {
        var created = new List<string>();
        var services = new ServiceCollection();
        foreach (var offer in offers)
        {
            services.AddAtomicStore(new AtomicStoreCandidate(offer.Name, offer.Order, _ => offer.Reach, _ =>
            {
                created.Add(offer.Name);
                return Store(offer.Reach!.Value);
            }));
        }
        foreach (var reach in needed)
            services.AddSingleton<IAtomicStoreNeeds>(new FixedNeed(reach));
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IAtomicStore>();
        return Assert.Single(created);
    }

    private static DelegatingAtomicStore Store(StoreReach reach) =>
        new DelegatingAtomicStore(new MemoryAtomicStore(TimeProvider.System)) { Reach = reach };

    private sealed record Offer(string Name, int Order, StoreReach? Reach);

    private sealed class FixedNeed(StoreReach reach) : IAtomicStoreNeeds
    {
        public IEnumerable<AtomicStoreNeed> Find(IServiceProvider services) => [new("A test", reach)];
    }

    private sealed class FileBackend : IQueueBackend
    {
        public (string Name, StoreReach Reach)? FindConnection(IServiceProvider services) => ("file", StoreReach.Machine);

        public QueueConnection CreateConnection(IServiceProvider services) =>
            throw new InvalidOperationException("The choice of the lock store must not open a connection.");
    }
}
