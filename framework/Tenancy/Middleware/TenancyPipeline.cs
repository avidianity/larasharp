namespace Larasharp.Framework.Tenancy.Middleware;

/// <summary>Remembers whether the application added the tenancy middleware.</summary>
internal sealed class TenancyPipeline
{
    internal bool IsAdded { get; set; }
}
