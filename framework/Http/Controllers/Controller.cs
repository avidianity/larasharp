using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Framework.Http.Controllers;

/// <summary>Base class for API controllers that declare their own attribute routes.</summary>
[ApiController]
public abstract class Controller : ControllerBase;
