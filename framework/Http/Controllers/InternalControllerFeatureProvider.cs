using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Larasharp.Framework.Http.Controllers;

/// <summary>Includes internal application controllers alongside MVC's public controllers.</summary>
internal sealed class InternalControllerFeatureProvider : ControllerFeatureProvider
{
    protected override bool IsController(TypeInfo typeInfo) =>
        typeInfo.IsNotPublic && !typeInfo.IsAbstract && !typeInfo.ContainsGenericParameters
        && typeInfo.IsSubclassOf(typeof(Controller)) && !typeInfo.IsDefined(typeof(NonControllerAttribute), inherit: true);
}
