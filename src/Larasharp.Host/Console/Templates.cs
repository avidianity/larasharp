namespace Larasharp.Host;

internal static class Templates
{
    private static string Folder(Arguments args) =>
        Path.Combine("src", "Larasharp.Host", "Modules", args.Get("module")!);

    internal static IEnumerable<SourceFile> Module(Arguments args)
    {
        var module = args.Get("module");
        yield return new(Path.Combine(Folder(args), $"{module}Module.cs"), $$"""
            using Microsoft.AspNetCore.Routing;

            namespace Larasharp.Host.Modules.{{module}};

            internal static class {{module}}Module
            {
                internal static void Map(IEndpointRouteBuilder routes)
                {
                    ArgumentNullException.ThrowIfNull(routes);
                }
            }
            """);
    }

    internal static IEnumerable<SourceFile> Event(Arguments args)
    {
        var name = args.Get("name");
        yield return new(Path.Combine(Folder(args), "Events", $"{name}.cs"), $$"""
            namespace Larasharp.Host.Modules.{{args.Get("module")}}.Events;

            internal sealed record {{name}}(Guid Id);
            """);
    }

    internal static IEnumerable<SourceFile> Listener(Arguments args)
    {
        var name = args.Get("name");
        var module = args.Get("module");
        yield return new(Path.Combine(Folder(args), "Listeners", $"{name}.cs"), $$"""
            using Larasharp.Host.Modules.{{module}}.Events;

            namespace Larasharp.Host.Modules.{{module}}.Listeners;

            internal static class {{name}}
            {
                internal static Task HandleAsync({{args.Get("event")}} message, CancellationToken cancellationToken)
                {
                    ArgumentNullException.ThrowIfNull(message);
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new InvalidOperationException(nameof({{name}}));
                }
            }
            """);
    }

    internal static IEnumerable<SourceFile> Endpoint(Arguments args)
    {
        var module = args.Get("module");
        var name = args.Get("name");
        var folder = Folder(args);
        yield return new(Path.Combine(folder, "V1", $"{name}.cs"), $$"""
            using Larasharp.Host.Modules.{{module}}.Handlers;

            namespace Larasharp.Host.Modules.{{module}}.V1;

            internal static class {{name}}
            {
                internal static void Map(IEndpointRouteBuilder routes) =>
                    routes.MapGet("/v1/{{module}}/{{name}}/{id:guid}", (Guid id) =>
                        {{name}}Validator.Valid(id) ? {{name}}Handler.Handle(id) : Results.UnprocessableEntity());
            }
            """);
        yield return new(Path.Combine(folder, "V1", $"{name}Validator.cs"), $$"""
            namespace Larasharp.Host.Modules.{{module}}.V1;

            internal static class {{name}}Validator
            {
                internal static bool Valid(Guid id) => id != Guid.Empty;
            }
            """);
        yield return new(Path.Combine(folder, "Handlers", $"{name}Handler.cs"), $$"""
            namespace Larasharp.Host.Modules.{{module}}.Handlers;

            internal static class {{name}}Handler
            {
                internal static IResult Handle(Guid id) => Results.StatusCode(StatusCodes.Status501NotImplemented);
            }
            """);
        yield return new(Path.Combine("tests", "Larasharp.Tests", module!, $"{name}Tests.cs"), $$"""
            using Xunit;

            namespace Larasharp.Tests.{{module}};

            public sealed class {{name}}Tests
            {
                [Fact]
                public void ReturnsSuccess() => Assert.Fail(nameof(ReturnsSuccess));

                [Fact]
                public void InvalidInputReturns422() => Assert.Fail(nameof(InvalidInputReturns422));

                [Fact]
                public void MissingTokenReturns401() => Assert.Fail(nameof(MissingTokenReturns401));

                [Fact]
                public void MissingPermissionReturns403() => Assert.Fail(nameof(MissingPermissionReturns403));

                [Fact]
                public void RejectsAnotherUsersRecord() => Assert.Fail(nameof(RejectsAnotherUsersRecord));
            }
            """);
    }
}
