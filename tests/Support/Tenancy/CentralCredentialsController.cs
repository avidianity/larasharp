using Larasharp.Framework.Tenancy.Routing;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Issues and checks the same credentials on central hosts.</summary>
[CentralRoute]
[Route("/central-credentials")]
internal sealed class CentralCredentialsController(IServiceProvider services) : TenantCredentialsController(services);
