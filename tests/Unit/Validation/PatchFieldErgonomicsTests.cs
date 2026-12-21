using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using Microsoft.AspNetCore.Mvc;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class PatchFieldErgonomicsTests
{
    public PatchFieldErgonomicsTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public void PatchFieldHelpersAndFactoriesWorkForSetAndUnset()
    {
        var unset = PatchFields.Unset<string>();
        var set = PatchFields.Set("bolt");
        var cleared = PatchFields.Set<string?>(null);

        Assert.False(unset.IsSet);
        Assert.Equal("fallback", unset.GetValueOrDefault("fallback"));
        Assert.Equal("bolt", set.GetValueOrDefault("fallback"));
        Assert.Null(cleared.GetValueOrDefault("fallback"));

        Assert.False(unset.Map(value => value?.Length ?? 0).IsSet);
        Assert.Equal(4, set.Map(value => value?.Length ?? 0).Value);

        var applied = new List<string?>();
        unset.Apply(applied.Add);
        set.Apply(applied.Add);
        cleared.Apply(applied.Add);
        Assert.Equal(["bolt", null], applied);

        Assert.Throws<ArgumentNullException>(() => set.Map<int>(null!));
        Assert.Throws<ArgumentNullException>(() => set.Apply(null!));
    }

    [Fact]
    public void PatchFieldJsonOmitsUnsetPropertiesAndPreservesExplicitNull()
    {
        var options = new JsonSerializerOptions();
        HttpKernel.Json(options);
        PatchFieldJson.Configure(options);

        var payload = new PatchDto(
            PatchFields.Set("Bolt"),
            PatchFields.Set<string?>(null),
            PatchFields.Unset<int>());

        var json = JsonSerializer.Serialize(payload, options);
        Assert.Equal("""{"name":"Bolt","notes":null}""", json);

        var roundTrip = JsonSerializer.Deserialize<PatchDto>(json, options);
        Assert.NotNull(roundTrip);
        Assert.True(roundTrip.Name.IsSet);
        Assert.Equal("Bolt", roundTrip.Name.Value);
        Assert.True(roundTrip.Notes.IsSet);
        Assert.Null(roundTrip.Notes.Value);
        Assert.False(roundTrip.Quantity.IsSet);
    }

    [Fact]
    public void PatchFieldJsonPreservesExistingShouldSerializeAndIgnoresNonObjects()
    {
        var customResolver = new DefaultJsonTypeInfoResolver();
        customResolver.Modifiers.Add(info =>
        {
            foreach (var prop in info.Properties)
            {
                if (prop.Name == "name")
                {
                    prop.ShouldSerialize = (_, _) => false;
                }
            }
        });
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            TypeInfoResolver = customResolver,
        };
        PatchFieldJson.Configure(options);

        var json = JsonSerializer.Serialize(new PatchDto(PatchFields.Set("Hidden"), PatchFields.Set<string?>("Visible"), default), options);
        Assert.Equal("""{"notes":"Visible"}""", json);
        Assert.Equal("[1,2]", JsonSerializer.Serialize(SampleNumbers, options));
    }

    [Fact]
    public void RuleForPatchGuardsAgainstUnsetValueTypesAndValidatesWhenSet()
    {
        var validator = new PatchDtoValidator();

        Assert.True(validator.Validate(new PatchDto(default, default, default)).IsValid);
        Assert.True(validator.Validate(new PatchDto(PatchFields.Set("Ok"), PatchFields.Set<string?>(null), PatchFields.Set(10))).IsValid);

        var failed = validator.Validate(new PatchDto(PatchFields.Set(""), PatchFields.Set<string?>(new string('x', 21)), PatchFields.Set(0)));
        Assert.False(failed.IsValid);
        Assert.Contains(failed.Errors, error => error.PropertyName == "name");
        Assert.Contains(failed.Errors, error => error.PropertyName == "notes");
        Assert.Contains(failed.Errors, error => error.PropertyName == "quantity");
    }

    [Fact]
    public async Task RequestValidatorRunsFluentValidationAndPatchNullChecks()
    {
        var services = new ServiceCollection();
        new ValidationServiceProvider(typeof(PatchFieldErgonomicsTests).Assembly, typeof(PatchFieldErgonomicsTests).Assembly).Register(services);
        services.AddRequestValidator<PatchDto, PatchDtoValidator>();
        services.AddRequestValidator(new InlineValidator<RenamedPatchDto>());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var validator = scope.ServiceProvider.GetRequiredService<IRequestValidator>();
        var ct = TestContext.Current.CancellationToken;

        Assert.Empty(await validator.ValidateAsync(new PatchDto(PatchFields.Set("Ok"), default, PatchFields.Set(5)), ct));
        await validator.ValidateOrThrowAsync(new PatchDto(PatchFields.Set("Ok"), default, PatchFields.Set(5)), ct);

        var errors = await validator.ValidateAsync(new PatchDto(PatchFields.Set<string>(null), default, PatchFields.Set(0)), ct);
        Assert.True(errors.ContainsKey("name"));
        Assert.True(errors.ContainsKey("quantity"));

        var renamedError = await Assert.ThrowsAsync<HttpException>(() =>
            validator.ValidateOrThrowAsync(new RenamedPatchDto(PatchFields.Set<string>(null)), ct));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, renamedError.Status);
        Assert.True(renamedError.Errors.ContainsKey("x-display-name"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            validator.ValidateAsync(new UnregisteredDto("x"), ct));
    }

    [Fact]
    public async Task ReadOnlyDictionaryWithoutIDictionaryReportsKeyPath()
    {
        var services = new ServiceCollection();
        services.AddSingleton(MessageCatalog.Load(AppContext.BaseDirectory));
        services.AddRequestValidator(new InlineValidator<ReadOnlyMapPatch>());
        services.AddScoped<IRequestValidator, RequestValidator>();
        await using var provider = services.BuildServiceProvider();
        var validator = provider.GetRequiredService<IRequestValidator>();

        var map = new CustomReadOnlyMap<NestedLeaf>(new Dictionary<string, NestedLeaf>
        {
            ["home"] = new(PatchFields.Set<string>(null)),
        });
        var errors = await validator.ValidateAsync(new ReadOnlyMapPatch(map), TestContext.Current.CancellationToken);

        Assert.True(errors.ContainsKey("addresses.home.city"));
        Assert.False(errors.ContainsKey("addresses.0.value.city"));
    }

    [Fact]
    public void RequestValidationSkipsUriParametersAndControllerInvalidNormalizesSegments()
    {
        var services = new ServiceCollection();
        services.AddSingleton(MessageCatalog.Load(AppContext.BaseDirectory));
        using var provider = services.BuildServiceProvider();

        var method = typeof(UriActionHolder).GetMethod(nameof(UriActionHolder.Handle))!;
        Assert.Empty(RequestValidation.Validators(method, provider));

        var context = new ActionContext
        {
            HttpContext = new DefaultHttpContext { RequestServices = provider },
        };
        context.ModelState.AddModelError("Items[0].FirstName", "bad");
        var error = Assert.Throws<HttpException>(() => ControllerValidation.Invalid(context));
        Assert.True(error.Errors.ContainsKey("items.0.first_name"));
    }

    private static readonly int[] SampleNumbers = [1, 2];

    private sealed record PatchDto(PatchField<string> Name, PatchField<string?> Notes, PatchField<int> Quantity);

    private sealed class PatchDtoValidator : AbstractValidator<PatchDto>
    {
        public PatchDtoValidator()
        {
            this.RuleForPatch(x => x.Name, rule => rule.NotEmpty().MaximumLength(20));
            this.RuleForPatch(x => x.Notes, rule => rule.MaximumLength(20));
            this.RuleForPatch(x => x.Quantity, rule => rule.InclusiveBetween(1, 100));
        }
    }

    private sealed record RenamedPatchDto([property: JsonPropertyName("x-display-name")] PatchField<string> DisplayName);

    private sealed record UnregisteredDto(string Value);

    private sealed record NestedLeaf(PatchField<string> City);

    private sealed record ReadOnlyMapPatch(CustomReadOnlyMap<NestedLeaf> Addresses);

    private sealed class CustomReadOnlyMap<TValue>(Dictionary<string, TValue> inner) : IReadOnlyDictionary<string, TValue>
    {
        public TValue this[string key] => inner[key];
        public IEnumerable<string> Keys => inner.Keys;
        public IEnumerable<TValue> Values => inner.Values;
        public int Count => inner.Count;
        public bool ContainsKey(string key) => inner.ContainsKey(key);
        public IEnumerator<KeyValuePair<string, TValue>> GetEnumerator() => inner.GetEnumerator();
        public bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value) => inner.TryGetValue(key, out value);
        IEnumerator IEnumerable.GetEnumerator() => inner.GetEnumerator();
    }

    private static class UriActionHolder
    {
        public static void Handle(Uri callback) => _ = callback;
    }
}
