using Larasharp.Framework.Pagination;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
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
                ApplyTypedIdParameters(operation, context.Description);

                return Task.CompletedTask;
            });
            settings.Configure?.Invoke(options);
        });

    private static void ApplyTypedIdParameters(OpenApiOperation operation, ApiDescription description)
    {
        if (operation.Parameters is not { Count: > 0 } parameters)
            return;
        foreach (var descriptor in description.ParameterDescriptions)
        {
            if (MapLocation(descriptor.Source) is { } location
                && (descriptor.ModelMetadata?.ModelType ?? descriptor.Type) is { } clrType
                && UlidSchemaTransformer.TryCreateSchema(clrType, nullable: false) is { } schema)
            {
                SetParameterSchema(parameters, location, descriptor.Name, schema);
            }
        }
    }

    private static void SetParameterSchema(
        IList<IOpenApiParameter> parameters, ParameterLocation location, string name, OpenApiSchema schema)
    {
        foreach (var parameter in parameters)
        {
            if (parameter is OpenApiParameter concrete
                && concrete.In == location
                && string.Equals(concrete.Name, name, StringComparison.Ordinal))
            {
                concrete.Schema = schema;
            }
        }
    }

    private static ParameterLocation? MapLocation(BindingSource? source) => source?.Id switch
    {
        "Path" => ParameterLocation.Path,
        "Query" => ParameterLocation.Query,
        "Header" => ParameterLocation.Header,
        _ => null,
    };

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
