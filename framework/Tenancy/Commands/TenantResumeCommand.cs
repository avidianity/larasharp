using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:resume {code}", "Let a paused tenant work again.")]
internal sealed class TenantResumeCommand(IDatabaseManager manager, TenantStore store)
    : TenantStatusCommand(manager, store, TenantStatus.Active, [TenantStatus.Paused]);
