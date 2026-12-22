using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class ServicesConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.SetService("sendgrid.api_key", config.Mail.SendGridApiKey);
        config.SetService("slack.webhook_url", config.Log.SlackWebhook);
        config.SetService("azure.storage_container", config.AzureContainer);
    }
}
