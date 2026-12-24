using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:close {code}", "Close a tenant for good. Its database stays.")]
internal sealed class TenantCloseCommand(IDatabaseManager manager, TenantStore store)
    : TenantStatusCommand(manager, store, TenantStatus.Closed, [TenantStatus.Provisioning, TenantStatus.Active, TenantStatus.Paused]);
