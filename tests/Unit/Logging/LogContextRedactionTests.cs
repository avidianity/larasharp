using Larasharp.Framework.Configuration;
using Larasharp.Framework.Context;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Collections;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Logging;

public sealed class LogContextRedactionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly string[] AnonymousTags = ["a", "b"];

    [Fact]
    public async Task TypedStringDictionariesRedactSensitiveKeysAndKeepOthers()
    {
        var context = await LogAsync(context => context
            .Add("headers", new Dictionary<string, string>
            {
                ["authorization"] = "Bearer raw-bearer",
                ["password"] = "raw-password",
                ["api_key"] = "raw-api-key",
                ["privateKey"] = "raw-private-key-camel",
                ["private-key"] = "raw-private-key-kebab",
                ["accept"] = "application/json",
            })
            .Add("readonly", new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
            {
                ["Cookie"] = "raw-cookie",
                ["host"] = "example.test",
            }))
            .Add("numbered", new SortedDictionary<int, string> { [1] = "one" }));

        AssertContext(context, """
            {
              "headers": { "authorization": "***", "password": "***", "api_key": "***", "privateKey": "***", "private-key": "***", "accept": "application/json" },
              "readonly": { "Cookie": "***", "host": "example.test" },
              "numbered": { "1": "one" }
            }
            """);
    }

    [Fact]
    public async Task KeyValuePairSequencesWriteAsRedactedObjects()
    {
        IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers =
        [
            new("Authorization", ["Bearer raw-bearer"]),
            new("Accept", ["application/json", "text/plain"]),
        ];
        var context = await LogAsync(context => context
            .Add("headers", headers)
            .Add("counts", new List<KeyValuePair<int, int>> { new(7, 9) })
            .Add("pairs", new List<KeyValuePair<string, string>>()));

        AssertContext(context, """
            {
              "headers": { "Authorization": "***", "Accept": ["application/json", "text/plain"] },
              "counts": { "7": 9 },
              "pairs": []
            }
            """);
    }

    [Fact]
    public async Task TypedSecretCollectionsRedactWithoutThrowing()
    {
        var context = await LogAsync(context => context
            .Add("vault", new Dictionary<string, Secret> { ["primary"] = new("raw-vault-1") })
            .Add("rotation", new List<Secret> { new("raw-list-1"), new("raw-list-2") })
            .Add("array", new Secret[] { new("raw-array") })
            .Add("mixed", new List<object?> { "visible", null, 4, new Secret("raw-mixed") }));

        AssertContext(context, """
            {
              "vault": { "primary": "***" },
              "rotation": ["***", "***"],
              "array": ["***"],
              "mixed": ["visible", null, 4, "***"]
            }
            """);
    }

    [Fact]
    public async Task ObjectsRecordsAndAnonymousTypesRedactSensitivePropertiesAndSecrets()
    {
        var context = await LogAsync(context => context
            .Add("account", new Account("ada", "raw-account-password", new Secret("raw-account-key"), new Profile("eu", "raw-profile-token")))
            .Add("anonymous", new { User = "grace", SessionToken = "raw-anonymous-token", Key = new Secret("raw-anonymous-key"), Tags = AnonymousTags })
            .Add("records", new List<Profile> { new("us", "raw-list-token") }));

        AssertContext(context, """
            {
              "account": { "Name": "ada", "Password": "***", "Key": "***", "Profile": { "Region": "eu", "AccessToken": "***" } },
              "anonymous": { "User": "grace", "SessionToken": "***", "Key": "***", "Tags": ["a", "b"] },
              "records": [{ "Region": "us", "AccessToken": "***" }]
            }
            """);
    }

    [Fact]
    public async Task JsonValuesAndNestedCollectionsRedactCleanly()
    {
        using var document = JsonDocument.Parse(
            """{"user":"ada","credentials":{"password":"raw-json-password"},"items":[{"token":"raw-json-token","n":1.5},true,null,"x"]}""");
        var node = JsonNode.Parse("""{"region":"eu","secret_value":"raw-node-secret","list":[{"cookie":"raw-node-cookie"}]}""");
        var context = await LogAsync(context => context
            .Add("element", document.RootElement.Clone())
            .Add("node", node)
            .Add("nested", new List<object?>
            {
                new Dictionary<string, object?> { ["webhook"] = "raw-nested-webhook", ["id"] = 3 },
                new Hashtable { ["private_key"] = "raw-hashtable-key", ["kind"] = "rsa" },
                new List<Dictionary<string, string>> { new() { ["passphrase"] = "raw-deep-passphrase", ["ok"] = "yes" } },
            })
            .Add("blob", new byte[] { 1, 2, 3 })
            .Add("when", new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero)));

        AssertContext(context, """
            {
              "element": { "user": "ada", "credentials": "***", "items": [{ "token": "***", "n": 1.5 }, true, null, "x"] },
              "node": { "region": "eu", "secret_value": "***", "list": [{ "cookie": "***" }] },
              "nested": [
                { "webhook": "***", "id": 3 },
                { "private_key": "***", "kind": "rsa" },
                [{ "passphrase": "***", "ok": "yes" }]
              ],
              "blob": "AQID",
              "when": "2026-12-22T00:00:00+00:00"
            }
            """);
    }

    [Fact]
    public async Task EdgeValuesWriteWithoutThrowing()
    {
        var context = await LogAsync(context => context
            .Add("undefined", default(JsonElement))
            .Add("unnamed", new Hashtable { [new NullTextKey()] = "value" }));

        AssertContext(context, """{ "undefined": null, "unnamed": { "": "value" } }""");
        Assert.Throws<NotSupportedException>(() =>
            JsonSerializer.Deserialize<Secret>("\"raw\"", LogContextWriter.SerializerOptions));
    }

    private static void AssertContext(JsonObject actual, string expected) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual.ToJsonString());

    private static async Task<JsonObject> LogAsync(Action<ContextRepository> populate)
    {
        using var fixture = new Fixture();
        var context = new ContextRepository();
        var recorder = new RecordingLogDriver();
        var log = new Log(
            fixture.LogOptions,
            fixture.Clock,
            fixture.Files,
            new LogContext("req-1", "1.0.0", "", "actor"),
            exporter: null,
            executionContext: context);
        populate(context);
        await log.Build(recorder, Severity.Debug).WriteAsync(Severity.Info, "redaction.checked", Token).ConfigureAwait(true);
        var entry = Assert.Single(recorder.Entries);
        return JsonNode.Parse(entry.Json)!["Context"]!.AsObject();
    }

    private sealed class NullTextKey
    {
        public override string? ToString() => null;
    }

    private sealed record Profile(string Region, string AccessToken);

    private sealed record Account(string Name, string Password, Secret Key, Profile Profile);

    private sealed class RecordingLogDriver : ILogDriver
    {
        public List<LogEntry> Entries { get; } = [];

        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
