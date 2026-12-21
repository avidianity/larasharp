using Larasharp.Framework.Support;
using System.Collections.Frozen;
using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using dotenv.net;

namespace Larasharp.Framework.Configuration;

public sealed class ApplicationOptions
{
    internal static readonly string[] Channels = ["daily", "single", "stderr", "stdout", "otel", "opentelemetry", "null"];

    private ApplicationOptions(Values values, string fileName)
    {
        FileName = fileName;
        App = new(values.Get("APP_NAME"), values.Choice("APP_ENV", "local", "testing", "staging", "production"));
        Database = values.ReadDatabase();
        DatabaseConfigured = Database.Password.Reveal() is not ("" or "change-me");
        Queue = new(values.Get("QUEUE_CONNECTION"));
        Cache = new(values.Get("CACHE_STORE"));
        Storage = new(values.Get("FILESYSTEM_DISK"));
        ValidateDatabase();
        if (Cache.Store == "redis" || Queue.Connection == "redis" || values.Has("REDIS_CONNECTION"))
            RedisConnection = new(values.Get("REDIS_CONNECTION"));
        if (Storage.Disk == "azure" || values.Has("AZURE_STORAGE_CONNECTION"))
        {
            AzureConnection = new(values.Get("AZURE_STORAGE_CONNECTION"));
            AzureContainer = values.Get("AZURE_STORAGE_CONTAINER");
        }
        FileOrigin = values.Endpoint("FILESYSTEM_URL");
        if (FileOrigin.Scheme != Uri.UriSchemeHttps || !FileOrigin.AbsolutePath.EndsWith('/', StringComparison.Ordinal))
            throw new InvalidDataException("FILESYSTEM_URL");
        FileKey = ReadFileKey(values, App.Environment);
        Mail = ReadMail(values);
        NotificationTransport = values.NotificationTransport(Mail.Mailer);
        RateLimits = new(values.Number("RATE_LIMIT_PER_MINUTE", int.MaxValue));
        Telemetry = new(values.Boolean("OTEL_ENABLED"), values.Endpoint("OTEL_EXPORTER_OTLP_ENDPOINT"));
        Log = ReadLogging(values);
        Display = values.Display.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private void ValidateDatabase()
    {
        if (!DatabaseConfigured && (App.Environment == "production" || Cache.Store == "database" || Queue.Connection == "database"))
            throw new InvalidDataException("DB_PASSWORD");
    }

    private static Secret ReadFileKey(Values values, string environment)
    {
        var key = values.Get("FILESYSTEM_KEY");
        if (key == "change-me" && environment is "local" or "testing")
            key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("FILESYSTEM_KEY");
        return new(key);
    }

    public string FileName { get; }
    public bool DatabaseConfigured { get; }
    public Secret? RedisConnection { get; }
    public Secret? AzureConnection { get; }
    public string? AzureContainer { get; }
    public Uri FileOrigin { get; }
    public Secret FileKey { get; }
    public AppOptions App { get; }
    public DatabaseOptions Database { get; }
    public QueueOptions Queue { get; }
    public CacheOptions Cache { get; }
    public StorageOptions Storage { get; }
    public MailOptions Mail { get; }
    public string NotificationTransport { get; }
    public LogOptions Log { get; }
    public RateLimitOptions RateLimits { get; }
    public TelemetryOptions Telemetry { get; }
    public FrozenDictionary<string, string> Display { get; }

    public static ApplicationOptions Load(string path)
    {
        FileProtection.Check(path);
        return Read(path);
    }

    public static ApplicationOptions LoadLocalDefaults(string root)
    {
        var options = Read(Path.Combine(root, ".env.example"));
        if (options.App.Environment != "local" || options.DatabaseConfigured)
            throw new InvalidDataException("APP_ENV");
        return options;
    }

    private static ApplicationOptions Read(string path)
    {
        var data = DotEnv.Read(new DotEnvOptions(ignoreExceptions: false, envFilePaths: [path],
            trimValues: true, overwriteExistingVars: true, supportVariableExpansion: false));
        return new(new Values(data), Path.GetFileName(path));
    }

    private static MailOptions ReadMail(Values values)
    {
        var name = values.Get("MAIL_MAILER");
        var failover = ReadMailerPool(values, "MAIL_FAILOVER_MAILERS", "failover", required: name == "failover");
        var roundRobin = ReadMailerPool(values, "MAIL_ROUNDROBIN_MAILERS", "roundrobin", required: name == "roundrobin");
        if (failover.Contains("roundrobin", StringComparer.Ordinal) && roundRobin.Contains("failover", StringComparer.Ordinal))
            throw new InvalidDataException("MAIL_FAILOVER_MAILERS");
        var smtp = UsesMailer(values, name, "smtp", "MAIL_HOST", failover, roundRobin);
        var sendGrid = UsesMailer(values, name, "sendgrid", "SENDGRID_API_KEY", failover, roundRobin);
        return new(name)
        {
            From = ReadOptionalMailAddress(values, "MAIL_FROM_ADDRESS", required: smtp || sendGrid),
            FromName = values.Has("MAIL_FROM_NAME") ? ReadSingleLine(values, "MAIL_FROM_NAME") : null,
            AlwaysTo = ReadOptionalMailAddress(values, "MAIL_ALWAYS_TO", required: false),
            AlwaysReplyTo = ReadOptionalMailAddress(values, "MAIL_ALWAYS_REPLY_TO", required: false),
            Smtp = smtp ? ReadSmtp(values) : null,
            SendGridApiKey = sendGrid ? new Secret(values.Get("SENDGRID_API_KEY")) : null,
            FailoverMailers = failover,
            RoundRobinMailers = roundRobin,
        };
    }

    private static bool UsesMailer(Values values, string active, string target, string indicatorKey, string[] failover, string[] roundRobin) =>
        active == target || values.Has(indicatorKey)
        || failover.Contains(target, StringComparer.Ordinal) || roundRobin.Contains(target, StringComparer.Ordinal);

    private static string? ReadOptionalMailAddress(Values values, string key, bool required)
    {
        if (!required && !values.Has(key))
            return null;
        var raw = values.Get(key);
        if (raw.AsSpan().IndexOfAny('\r', '\n') >= 0 || !MailAddress.TryCreate(raw, out var address) || address.Address != raw)
            throw new InvalidDataException(key);
        return raw;
    }

    private static string ReadSingleLine(Values values, string key)
    {
        var raw = values.Get(key);
        if (raw.AsSpan().IndexOfAny('\r', '\n') >= 0)
            throw new InvalidDataException(key);
        return raw;
    }

    private static string[] ReadMailerPool(Values values, string key, string disallowed, bool required)
    {
        if (!required && !values.Has(key))
            return [];
        var raw = values.Get(key).Split(',', StringSplitOptions.TrimEntries);
        if (raw.Length == 0 || raw.Any(item => !ValidChannel(item) || string.Equals(item, disallowed, StringComparison.Ordinal))
            || raw.Distinct(StringComparer.Ordinal).Count() != raw.Length)
            throw new InvalidDataException(key);
        return raw;
    }

    private static SmtpOptions ReadSmtp(Values values)
    {
        var host = values.Get("MAIL_HOST");
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new InvalidDataException("MAIL_HOST");
        var port = values.Has("MAIL_PORT") ? values.Number("MAIL_PORT", 65535) : 587;
        var tls = !values.Has("MAIL_STARTTLS") || values.Boolean("MAIL_STARTTLS");
        var authenticate = values.Has("MAIL_USERNAME") || values.Has("MAIL_PASSWORD");
        if (!tls && (authenticate || values.Get("APP_ENV") is not ("local" or "testing")))
            throw new InvalidDataException("MAIL_STARTTLS");
        if (!authenticate)
            return new(host, port, tls);
        return new(host, port, tls, values.Get("MAIL_USERNAME"), new Secret(values.Get("MAIL_PASSWORD")));
    }

    private static LogOptions ReadLogging(Values values)
    {
        var stack = values.Get("LOG_STACK").Split(',', StringSplitOptions.TrimEntries);
        if (stack.Distinct(StringComparer.Ordinal).Count() != stack.Length || stack.Contains("stack", StringComparer.Ordinal)
            || stack.Any(name => !ValidChannel(name)))
            throw new InvalidDataException("LOG_STACK");
        var channel = values.Get("LOG_CHANNEL");
        if (!ValidChannel(channel))
            throw new InvalidDataException("LOG_CHANNEL");
        var minimum = values.Level("LOG_LEVEL");
        var customLevels = values.CustomLogLevelChannels().Where(ValidChannel);
        var levels = Channels.Concat(stack).Concat(customLevels).Append(channel).Append("slack").Append("stack")
            .Distinct(StringComparer.Ordinal).ToFrozenDictionary(name => name,
                name => values.Level($"LOG_{name.ToUpperInvariant()}_LEVEL", name == "stack" ? Severity.Debug : minimum),
                StringComparer.Ordinal);
        var slack = channel == "slack"
            || (channel == "stack" && stack.Contains("slack", StringComparer.Ordinal))
            || values.Has("LOG_SLACK_WEBHOOK_URL");
        return new(channel, Array.AsReadOnly(stack), values.Number("LOG_DAILY_DAYS", 36500), levels)
        {
            DefaultLevel = minimum,
            SlackWebhook = slack ? ReadWebhook(values) : null,
        };
    }

    private static bool ValidChannel(string name) => name.Length > 0 &&
        name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static Secret ReadWebhook(Values values)
    {
        const string key = "LOG_SLACK_WEBHOOK_URL";
        var uri = values.Endpoint(key);
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.Host is not ("hooks.slack.com" or "hooks.slack-gov.com")
            || !uri.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal)
            || uri.Segments.Length != 5 || uri.AbsolutePath.EndsWith('/', StringComparison.Ordinal)
            || uri.Segments.Skip(1).Any(segment => segment.Trim('/').Length == 0))
            throw new InvalidDataException(key);
        return new Secret(uri.AbsoluteUri);
    }

    private sealed class Values(IDictionary<string, string> data)
    {
        internal Dictionary<string, string> Display { get; } = new(StringComparer.Ordinal);

        internal DatabaseOptions ReadDatabase()
        {
            if (!data.Keys.Any(key => key.StartsWith("DB_", StringComparison.Ordinal)))
                return new("", 5432, "", "", new Secret(""));
            return new DatabaseOptions(Get("DB_HOST"), Number("DB_PORT", 65535), Get("DB_DATABASE"), Get("DB_USERNAME"),
                new Secret(OptionalString("DB_PASSWORD") ?? ""))
            {
                Driver = OptionalString("DB_CONNECTION") ?? "pgsql",
                ReadHosts = OptionalList("DB_READ_HOSTS"),
                Sticky = OptionalBool("DB_STICKY", fallback: true),
                SslMode = OptionalString("DB_SSLMODE"),
                CommandTimeoutSeconds = OptionalNumber("DB_TIMEOUT", 3600),
                MaxPoolSize = OptionalNumber("DB_MAX_POOL_SIZE", 10000),
                RequireHistoryTriggers = OptionalBool("DB_REQUIRE_HISTORY_TRIGGERS", fallback: true),
            };
        }

        private string? OptionalString(string key) => Has(key) ? Get(key) : null;
        private bool OptionalBool(string key, bool fallback) => Has(key) ? Boolean(key) : fallback;
        private int? OptionalNumber(string key, int maximum) => Has(key) ? Number(key, maximum) : null;
        private string[] OptionalList(string key) => Has(key)
            ? Get(key).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : [];

        internal string NotificationTransport(string mailer) => Has("NOTIFICATION_TRANSPORT")
            ? Get("NOTIFICATION_TRANSPORT") : mailer == "array" ? "array" : "log";

        internal bool Has(string key) => data.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);

        internal IEnumerable<string> CustomLogLevelChannels() => data.Keys
            .Where(key => key.StartsWith("LOG_", StringComparison.Ordinal)
                && key.EndsWith("_LEVEL", StringComparison.Ordinal)
                && key.Length > 10)
            .Select(key => ToAsciiLower(key[4..^6]));

        private static string ToAsciiLower(string value) =>
            string.Create(value.Length, value, static (span, source) =>
            {
                for (var i = 0; i < source.Length; i++)
                    span[i] = char.IsAsciiLetterUpper(source[i]) ? (char)(source[i] + 32) : source[i];
            });

        internal string Get(string key)
        {
            if (!data.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
                throw new InvalidDataException(key);
            Display[key] = key is "DB_PASSWORD" or "REDIS_CONNECTION" or "AZURE_STORAGE_CONNECTION" or "FILESYSTEM_KEY"
                or "MAIL_PASSWORD" or "SENDGRID_API_KEY" or "LOG_SLACK_WEBHOOK_URL" ? "***" : value;
            return value;
        }

        internal int Number(string key, int maximum) =>
            int.TryParse(Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number > 0 && number <= maximum ? number : throw new InvalidDataException(key);

        internal string Choice(string key, params string[] choices)
        {
            var value = Get(key);
            return choices.Contains(value, StringComparer.Ordinal) ? value : throw new InvalidDataException(key);
        }

        internal bool Boolean(string key) =>
            bool.TryParse(Get(key), out var value) ? value : throw new InvalidDataException(key);

        internal Uri Endpoint(string key) =>
            Uri.TryCreate(Get(key), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
                ? uri : throw new InvalidDataException(key);

        internal Severity Level(string key, Severity? fallback = null)
        {
            if (fallback.HasValue && !Has(key))
                return fallback.Value;
            var value = Get(key);
            return Enum.TryParse<Severity>(value, true, out var level)
                && value.Equals(Enum.GetName(level), StringComparison.OrdinalIgnoreCase)
                ? level : throw new InvalidDataException(key);
        }
    }
}
