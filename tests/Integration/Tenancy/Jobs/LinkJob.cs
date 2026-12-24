using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Queue;
using System.Text;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Saves a file, and shares its links in the journal and in an email.</summary>
internal sealed class LinkJob : Job
{
    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var services = context.Services!;
        var disk = services.GetRequiredService<FilesystemManager>().Disk();
        var tenant = TenantJobEvents.Tenant(services);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("file of " + tenant));
        await disk.PutAsync("report.txt", content, Visibility.Public, cancellationToken).ConfigureAwait(false);
        services.GetRequiredService<Journal>().Add($"{tenant}:{disk.TemporaryUrl("report.txt", TimeSpan.FromMinutes(5))}");
        await services.GetRequiredService<IMailManager>()
            .SendAsync(new Email("user@example.com", disk.Url("report.txt").AbsoluteUri, "Body"), cancellationToken).ConfigureAwait(false);
    }
}
