using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:migrate {--tenant=} {--pretend} {--no-history-check} {--force}", "Apply the tenant migrations to every tenant database, or to one.")]
internal sealed class TenantMigrateCommand(
    IDatabaseManager manager, TenantStore store, TenantDatabases databases, TenantVisits visits, IApplicationExceptionHandler exceptions)
    : TenantDatabaseCommand(manager, store, databases, visits, exceptions, "migrate");
