using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:migrate:rollback {--tenant=} {--step=} {--pretend} {--force}", "Undo the last migrations of every tenant database, or of one.")]
internal sealed class TenantMigrateRollbackCommand(
    IDatabaseManager manager, TenantStore store, TenantDatabases databases, TenantVisits visits, IApplicationExceptionHandler exceptions)
    : TenantDatabaseCommand(manager, store, databases, visits, exceptions, "migrate:rollback");
