using FluentValidation;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Context;
using Larasharp.Framework.Http;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Pagination;

public sealed class UlidCursorTests
{
    private sealed class UlidJob(Ulid orderId, Ulid? batchId) : Job
    {
        public Ulid OrderId { get; } = orderId;
        public Ulid? BatchId { get; } = batchId;

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record UlidValidatedInput(Ulid Id, Ulid? AllowedId, PatchField<Ulid> PatchId, string? UlidText);

    private sealed class UlidInputValidator : Validator<UlidValidatedInput>
    {
        private readonly Ulid allowed;

        public UlidInputValidator(Ulid allowed) => this.allowed = allowed;

        protected override void Rules(RuleBuilder<UlidValidatedInput> rules) =>
            rules.Field(x => x.Id, "required")
                .Field(x => x.AllowedId, [Rule.In(allowed.ToString())])
                .Patch(x => x.PatchId, "required")
                .Field(x => x.UlidText, "ulid");
    }

    [Fact]
    public void CursorPaginationPagesOverUlidKeys()
    {
        var messages = MessageCatalog.Load(AppContext.BaseDirectory);
        var baseTime = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var ids = Enumerable.Range(0, 5).Select(i => Ulid.New(baseTime.AddMilliseconds(i))).ToArray();

        var first = PageFactory.Of(ids, static id => id, PageQuery.Create(2), messages);
        Assert.Equal(ids[..2], first.Data);
        Assert.NotNull(first.Meta.NextCursor);

        var decoded = PageQuery.Create(2, first.Meta.NextCursor).GetKey<Ulid>(messages);
        Assert.Equal(ids[1], decoded);
        Assert.Equal(ids[1], PageQuery.Create(2, first.Meta.NextCursor).GetKey<Ulid?>(messages));

        var second = PageFactory.Of(ids, static id => id, PageQuery.Create(2, first.Meta.NextCursor), messages);
        Assert.Equal(ids[2..4], second.Data);

        var desc = PageFactory.OfDescending(ids.Reverse(), static id => id, PageQuery.Create(2), messages);
        Assert.Equal([ids[4], ids[3]], desc.Data);
        var descNext = PageFactory.OfDescending(ids.Reverse(), static id => id, PageQuery.Create(2, desc.Meta.NextCursor), messages);
        Assert.Equal([ids[2], ids[1]], descNext.Data);
    }

    [Fact]
    public async Task ContextCacheQueueJwtAndValidationSupportUlid()
    {
        var id = Ulid.New();
        var clock = new Clock();

        // Context
        var context = new ContextRepository();
        context.Add("ulid", id);
        var restored = new ContextRepository();
        restored.Hydrate(context.Dehydrate());
        Assert.Equal(id, restored.Get<Ulid>("ulid"));

        // Cache
        using var arrayCache = new ArrayCache(clock);
        var cache = new CacheStore(arrayCache, "ulid-test", () => clock.Now());
        await cache.PutAsync("item", id, TimeSpan.FromMinutes(5)).ConfigureAwait(true);
        Assert.Equal(id, await cache.GetAsync<Ulid>("item", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true));

        // Queue job payload JSON round trip
        var job = new UlidJob(id, null);
        var json = JsonSerializer.Serialize(job);
        Assert.Contains($"\"{id}\"", json, StringComparison.Ordinal);
        var deserializedJob = JsonSerializer.Deserialize<UlidJob>(json)!;
        Assert.Equal(id, deserializedJob.OrderId);
        Assert.Null(deserializedJob.BatchId);

        // JWT claim
        var signingKey = JwtSigningKey.FromSymmetric(new Secret("0123456789abcdef0123456789abcdef"), "k1");
        var jwt = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.HS256, SigningKey = signingKey, Issuer = "test", Audience = "test" }, clock);
        var token = jwt.CreateToken(new Dictionary<string, object?> { ["sub"] = id });
        Assert.Equal(id.ToString(), jwt.Validate(token).Subject);

        // Validation
        var validator = new UlidInputValidator(id);
        var validResult = await ((IValidator<UlidValidatedInput>)validator).ValidateAsync(
            new UlidValidatedInput(id, id, PatchFields.Set(id), id.ToString("U", System.Globalization.CultureInfo.InvariantCulture)),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(validResult.IsValid);

        var invalidResult = await ((IValidator<UlidValidatedInput>)validator).ValidateAsync(
            new UlidValidatedInput(Ulid.Empty, Ulid.New(), PatchFields.Set(Ulid.Empty), "not-a-ulid"),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.False(invalidResult.IsValid);
        var fields = invalidResult.Errors
            .Select(static e => Str.Snake(e.PropertyName.Replace(".Value", "", StringComparison.Ordinal)))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("id", fields);
        Assert.Contains("allowed_id", fields);
        Assert.Contains("patch_id", fields);
        Assert.Contains("ulid_text", fields);
    }
}
