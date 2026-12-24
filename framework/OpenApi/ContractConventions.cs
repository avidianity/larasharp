using Larasharp.Framework.Pagination;
using Larasharp.Framework.Support;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.OpenApi;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.OpenApi;

/// <summary>Document and operation transformers that keep the contract stable and complete.</summary>
internal static class ContractConventions
{
    public static IServiceCollection AddContract(this IServiceCollection services, OpenApiSettings settings) =>
        services.AddOpenApi(settings.Name, options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.AddDocumentTransformer((document, context, _) =>
            {
                var environment = context.ApplicationServices.GetRequiredService<IHostEnvironment>();
                document.Info = new OpenApiInfo { Title = settings.Title ?? environment.ApplicationName, Version = settings.Version };
                document.Servers = [];
                return Task.CompletedTask;
            });
            options.AddSchemaTransformer<UlidSchemaTransformer>();
            options.AddSchemaTransformer<ValidationSchemaTransformer>();
            options.AddOperationTransformer(static (operation, context, _) =>
            {
                var action = context.Description.ActionDescriptor;
                var page = action.Parameters.FirstOrDefault(parameter => parameter.ParameterType == typeof(PageQuery));
                var offset = action.Parameters.FirstOrDefault(parameter => parameter.ParameterType == typeof(OffsetPageQuery));
                var bound = page ?? offset;
                if (bound is not null && operation.Parameters is { } parameters)
                    operation.Parameters = [.. parameters.Where(parameter => parameter.In != ParameterLocation.Query || parameter.Name != bound.Name)];
                if (page is not null)
                    AddCursorParameters(operation);
                else if (offset is not null)
                    AddOffsetParameters(operation);
                ApplyUlidParameters(operation, action);

                return Task.CompletedTask;
            });
            settings.Configure?.Invoke(options);
        });

    private static void ApplyUlidParameters(OpenApiOperation operation, ActionDescriptor action)
    {
        if (operation.Parameters is not { Count: > 0 } parameters)
            return;
        foreach (var descriptor in action.Parameters)
        {
            var underlying = Nullable.GetUnderlyingType(descriptor.ParameterType);
            if ((underlying ?? descriptor.ParameterType) != typeof(Ulid))
                continue;
            foreach (var parameter in parameters)
            {
                if (parameter is OpenApiParameter concrete && string.Equals(concrete.Name, descriptor.Name, StringComparison.Ordinal))
                    concrete.Schema = UlidSchemaTransformer.CreateSchema(nullable: false);
            }
        }
    }

    private static void AddCursorParameters(OpenApiOperation operation)
    {
        AddPerPageParameter(operation);
        operation.Parameters!.Add(new OpenApiParameter
        {
            Name = PageQuery.CursorField,
            In = ParameterLocation.Query,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = PageQuery.MaxCursorLength },
        });
    }

    private static void AddOffsetParameters(OpenApiOperation operation)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = OffsetPageQuery.PageField,
            In = ParameterLocation.Query,
            Schema = new OpenApiSchema
            {
                Type = JsonSchemaType.Integer,
                Format = "int32",
                Minimum = "1",
                Maximum = int.MaxValue.ToString(CultureInfo.InvariantCulture),
                Default = JsonValue.Create(OffsetPageQuery.DefaultPage),
            },
        });
        AddPerPageParameter(operation);
    }

    private static void AddPerPageParameter(OpenApiOperation operation)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = PageQuery.PerPageField,
            In = ParameterLocation.Query,
            Schema = new OpenApiSchema
            {
                Type = JsonSchemaType.Integer,
                Format = "int32",
                Minimum = "1",
                Maximum = PageQuery.MaxPerPage.ToString(CultureInfo.InvariantCulture),
                Default = JsonValue.Create(PageQuery.DefaultPerPage),
            },
        });
    }
}
