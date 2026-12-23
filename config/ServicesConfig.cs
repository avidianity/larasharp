using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class ServicesConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.Section("services", new()
        {
            ["sendgrid"] = new ConfigMap
            {
                ["api_key"] = env.OptionalSecret("SENDGRID_API_KEY") ?? config.Mail.SendGridApiKey,
            },
            ["slack"] = new ConfigMap
            {
                ["webhook_url"] = env.OptionalSecret("LOG_SLACK_WEBHOOK_URL") ?? config.Log.SlackWebhook,
            },
            ["azure"] = new ConfigMap
            {
                ["storage_container"] = env.OptionalString("AZURE_STORAGE_CONTAINER") ?? config.AzureContainer,
            },
        });
    }
}
