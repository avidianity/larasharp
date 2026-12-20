using Larasharp.Framework.Pagination;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;

namespace Larasharp.Framework.OpenApi;

/// <summary>Document and operation transformers that keep the contract stable and complete.</summary>
internal static class ContractConventions
{
    /// <summary>The OpenAPI document name and URL version.</summary>
    public const string DocumentName = "v1";

    /// <summary>Registers the v1 document with the framework's transformers.</summary>
    public static IServiceCollection AddContract(this IServiceCollection services) =>
        services.AddOpenApi(DocumentName, options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.AddDocumentTransformer(static (document, context, _) =>
            {
                var environment = context.ApplicationServices.GetRequiredService<IHostEnvironment>();
                document.Info = new OpenApiInfo { Title = environment.ApplicationName, Version = DocumentName };
                document.Servers = [];
                return Task.CompletedTask;
            });
            options.AddSchemaTransformer<ValidationSchemaTransformer>();
            options.AddOperationTransformer(static (operation, context, _) =>
            {
                var action = context.Description.ActionDescriptor;
                var page = action.Parameters.FirstOrDefault(parameter => parameter.ParameterType == typeof(PageQuery));
                if (page is not null && operation.Parameters is { } parameters)
                    operation.Parameters = [.. parameters.Where(parameter => parameter.In != ParameterLocation.Query || parameter.Name != page.Name)];
                if (page is not null || action.EndpointMetadata.OfType<PaginationMetadata>().Any())
                {
                    AddPageParameters(operation);
                }

                return Task.CompletedTask;
            });
        });

    private static void AddPageParameters(OpenApiOperation operation)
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
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = PageQuery.CursorField,
            In = ParameterLocation.Query,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = PageQuery.MaxCursorLength },
        });
    }
}
