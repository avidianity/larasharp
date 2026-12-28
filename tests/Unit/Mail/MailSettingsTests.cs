using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Bootstrap;
using Xunit;

namespace Larasharp.Tests.Unit.Mail;

/// <summary>Reading never demands a setting. The check at startup does, and it sees the changes in code.</summary>
public sealed class MailSettingsTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("mail settings ");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => workspace.Delete(true);

    [Fact]
    public void ReadDemandsNothing()
    {
        var mail = new SettingsStore(new Dictionary<string, string>()).Get<MailSettings>();
        Assert.Equal(("", null, new SmtpOptions("", 587), null), (mail.Mailer, mail.From, mail.Smtp, mail.SendGridApiKey));
    }

    [Fact]
    public void ChangeSuppliesTheMissingValues()
    {
        var store = new SettingsStore(new Dictionary<string, string> { ["MAIL_USERNAME"] = "user", ["MAIL_PORT"] = "2525" });
        store.Change<MailSettings>((mail, _) => mail with
        {
            Mailer = "smtp",
            From = "sender@example.test",
            Smtp = mail.Smtp with { Host = "localhost", Password = new Secret("private") },
        });
        using var services = new ServiceCollection().BuildServiceProvider();
        store.Get<MailSettings>().Check(services);
        Assert.Equal(2525, store.Get<MailSettings>().Smtp.Port);
    }

    [Fact]
    public void CheckSeesTheChangedValues()
    {
        var store = new SettingsStore(new Dictionary<string, string> { ["MAIL_MAILER"] = "log" });
        store.Change<MailSettings>((mail, _) => mail with { From = "sender@example.test", Smtp = new("localhost", 0) });
        using var services = new ServiceCollection().BuildServiceProvider();
        var error = Assert.Throws<InvalidDataException>(() => store.Get<MailSettings>().Check(services));
        Assert.Equal("MAIL_PORT must be between 1 and 65535.", error.Message);
    }

    [Theory]
    [InlineData("about")]
    [InlineData("schedule:list")]
    [InlineData("queue:work", "--stop-when-empty", "--once")]
    [InlineData("serve", "--urls=http://127.0.0.1:0")]
    public async Task WrongSettingStopsTheCommandBeforeAnyWork(params string[] command)
    {
        WriteEnv(("MAIL_MAILER", "smtp"));
        var boot = new BootProbe();
        Assert.Equal((1, "MAIL_FROM_ADDRESS is required."), await RunAsync(boot, command));
        Assert.False(boot.IsBooted);
    }

    [Theory]
    [InlineData("acme", "log", "MAIL_MAILER names a driver that no installed package registers. Registered: array, failover, log, roundrobin, sendgrid, smtp.")]
    [InlineData("failover", "log,acme", "MAIL_FAILOVER_MAILERS names a driver that no installed package registers. Registered: array, failover, log, roundrobin, sendgrid, smtp.")]
    [InlineData("smtp://user:hunter2@mail.test", "log", "MAIL_MAILER names a driver that no installed package registers. Registered: array, failover, log, roundrobin, sendgrid, smtp.")]
    public async Task WrongMailerStopsAboutAndTheOtherCommands(string mailer, string pool, string message)
    {
        WriteEnv(("MAIL_MAILER", mailer), ("MAIL_FAILOVER_MAILERS", pool));
        Assert.Equal((1, message), await RunAsync(new BootProbe(), ["about"]).ConfigureAwait(true));
        Assert.Equal((1, message), await RunAsync(new BootProbe(), ["schedule:list"]).ConfigureAwait(true));
    }

    [Theory]
    [InlineData(true, "mail: acme")]
    [InlineData(false, "mail: ***")]
    public async Task AboutAcceptsTheOwnTransportOfTheApplication(bool named, string expected)
    {
        WriteEnv(("MAIL_MAILER", "acme"));
        var own = new BootProbe(services =>
        {
            services.AddSingleton<IMailTransport>(new ArrayMailTransport());
            if (named)
                services.AddKeyedSingleton<IMailTransport>("acme", new ArrayMailTransport());
        });
        var (exit, output) = await RunAsync(own, ["about"]).ConfigureAwait(true);
        Assert.Equal(0, exit);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        if (!named)
            Assert.DoesNotContain("acme", output, StringComparison.Ordinal);
        Assert.False(own.IsBooted);
    }

    [Fact]
    public async Task OwnTransportNeedsNoRegisteredName()
    {
        WriteEnv(("MAIL_MAILER", "acme"));
        await StartAsync(static services => services.AddSingleton<IMailTransport>(new ArrayMailTransport()));
        await StartAsync(static services => MailFake.Register(services));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(static _ => { }));
        Assert.Equal("MAIL_MAILER names a driver that no installed package registers. Registered: array, failover, log, roundrobin, sendgrid, smtp.", error.Message);
    }

    [Theory]
    [InlineData("failover", "MAIL_FAILOVER_MAILERS")]
    [InlineData("roundrobin", "MAIL_ROUNDROBIN_MAILERS")]
    public async Task UnknownMailerOfAPoolStopsTheStart(string pool, string setting)
    {
        WriteEnv(("MAIL_MAILER", pool), (setting, "log,acme"));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(static _ => { }));
        Assert.Equal($"{setting} names a driver that no installed package registers. Registered: array, failover, log, roundrobin, sendgrid, smtp.", error.Message);
        await StartAsync(static services => MailFake.Register(services));
    }

    internal static void Check(SettingsStore options)
    {
        using var services = new ServiceCollection().AddSingleton(options.Get<AppOptions>()).BuildServiceProvider();
        options.Get<MailSettings>().Check(services);
    }

    private void WriteEnv(params (string Key, string Value)[] settings) =>
        TestEnvFile.Write(workspace.FullName, settings.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal));

    private async Task StartAsync(Action<IServiceCollection> configure)
    {
        var app = Define(new BootProbe()).CreateWeb(["--urls", "http://127.0.0.1:0"], new ApplicationBuilderOptions { Services = configure }, workspace.FullName);
        await using (app.ConfigureAwait(true))
        {
            await app.StartAsync(Token).ConfigureAwait(true);
            await app.StopAsync(Token).ConfigureAwait(true);
        }
    }

    private async Task<(int Exit, string Output)> RunAsync(BootProbe boot, string[] command)
    {
        using var output = new StringWriter();
        var exit = await Define(boot).CreateConsole(workspace.FullName).RunAsync(command, output, output, input: null, Token).ConfigureAwait(true);
        return (exit, output.ToString().Trim());
    }

    private static ApplicationDefinition Define(BootProbe boot) =>
        ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithProviders(() => [boot]);

    private sealed class BootProbe(Action<IServiceCollection>? register = null) : IServiceProviderModule
    {
        internal bool IsBooted { get; private set; }

        public void Register(IServiceCollection services) => register?.Invoke(services);

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            IsBooted = true;
            return Task.CompletedTask;
        }
    }
}
