using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Larasharp.Framework.Http.Controllers;

/// <summary>Discovers public and internal controllers that inherit the framework API conventions.</summary>
internal sealed class InternalControllerFeatureProvider : ControllerFeatureProvider
{
    protected override bool IsController(TypeInfo typeInfo) =>
        !typeInfo.IsNested && !typeInfo.IsAbstract && !typeInfo.ContainsGenericParameters
        && typeInfo.IsSubclassOf(typeof(Controller)) && !typeInfo.IsDefined(typeof(NonControllerAttribute), inherit: true);
}
