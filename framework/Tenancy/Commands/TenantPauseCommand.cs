using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:pause {code}", "Stop the requests and jobs of a tenant for a while.")]
internal sealed class TenantPauseCommand(IDatabaseManager manager, TenantStore store)
    : TenantStatusCommand(manager, store, TenantStatus.Paused, [TenantStatus.Active]);
