using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:db:seed {--tenant=} {--class=} {--force}", "Seed every tenant database, or one.")]
internal sealed class TenantSeedCommand(
    IDatabaseManager manager, TenantStore store, TenantDatabases databases, TenantVisits visits, IApplicationExceptionHandler exceptions)
    : TenantDatabaseCommand(manager, store, databases, visits, exceptions, "db:seed");
