namespace Larasharp.Platform.Console.Stubs;

internal static class Templates
{
    private static string Folder(Arguments args) =>
        Path.Combine("app", "Modules", args.Get("module")!);

    internal static IEnumerable<SourceFile> Module(Arguments args)
    {
        var module = args.Get("module");
        yield return new(Path.Combine(Folder(args), $"{module}Module.cs"), $$"""
            namespace Larasharp.Host.Modules.{{module}};

            internal static class {{module}}Module
            {
                internal static void Map(RouteGroupBuilder routes)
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
            using Larasharp.Platform.Events;

            namespace Larasharp.Host.Modules.{{module}}.Listeners;

            internal sealed class {{name}} : IListener<{{args.Get("event")}}>
            {
                public Task HandleAsync({{args.Get("event")}} message, CancellationToken cancellationToken)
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
        var route = System.Text.Json.JsonNamingPolicy.KebabCaseLower;
        var path = $"/{route.ConvertName(module!)}/{route.ConvertName(name!)}";
        yield return new(Path.Combine(folder, "Http", "V1", $"{name}.cs"), $$"""
            using Larasharp.Platform.Validation;
            using Larasharp.Host.Modules.{{module}}.Actions;
            using Larasharp.Host.Modules.{{module}}.Http.Requests;

            namespace Larasharp.Host.Modules.{{module}}.Http.V1;

            internal static class {{name}}
            {
                internal static void Register(IServiceCollection services) =>
                    services.AddRequestValidator(new {{name}}Validator());

                internal static void Map(RouteGroupBuilder v1) =>
                    v1.MapGet("{{path}}/{id:guid}", ([AsParameters] {{name}}Request request) =>
                        {{name}}Handler.Handle(request.Id));
            }
            """);
        yield return new(Path.Combine(folder, "Http", "Requests", $"{name}Request.cs"), $$"""
            namespace Larasharp.Host.Modules.{{module}}.Http.Requests;

            internal sealed record {{name}}Request(Guid Id);
            """);
        yield return new(Path.Combine(folder, "Http", "Requests", $"{name}Validator.cs"), $$"""
            using FluentValidation;

            namespace Larasharp.Host.Modules.{{module}}.Http.Requests;

            internal sealed class {{name}}Validator : AbstractValidator<{{name}}Request>
            {
                public {{name}}Validator() => RuleFor(request => request.Id).NotEmpty();
            }
            """);
        yield return new(Path.Combine(folder, "Actions", $"{name}Handler.cs"), $$"""
            namespace Larasharp.Host.Modules.{{module}}.Actions;

            internal static class {{name}}Handler
            {
                internal static IResult Handle(Guid id) => Results.StatusCode(StatusCodes.Status501NotImplemented);
            }
            """);
        yield return new(Path.Combine("tests", "Feature", module!, $"{name}Tests.cs"), $$"""
            using Xunit;

            namespace Larasharp.Tests.Feature.{{module}};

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
