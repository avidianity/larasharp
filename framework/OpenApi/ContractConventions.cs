using Larasharp.Framework.Pagination;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;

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

                return Task.CompletedTask;
            });
            settings.Configure?.Invoke(options);
        });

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
                Maximum = PageQuery.MaxPerPage.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Default = JsonValue.Create(PageQuery.DefaultPerPage),
            },
        });
    }
}
