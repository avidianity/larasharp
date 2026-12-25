using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:migrate:status {--tenant=}", "Show the migrations of every tenant database, or of one.")]
internal sealed class TenantMigrateStatusCommand(
    IDatabaseManager manager, TenantStore store, TenantDatabases databases, TenantVisits visits, IApplicationExceptionHandler exceptions)
    : TenantDatabaseCommand(manager, store, databases, visits, exceptions, "migrate:status");
