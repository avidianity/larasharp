using FluentValidation;
using System.Reflection;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.Validation.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Framework.Validation;

public sealed class ValidationServiceProvider : IServiceProviderModule
{
    private readonly Assembly[] assemblies;

    public ValidationServiceProvider(Assembly application)
        : this([application ?? throw new ArgumentNullException(nameof(application))])
    {
    }

    public ValidationServiceProvider(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        this.assemblies = [.. assemblies.Where(assembly => assembly is not null).Distinct()];
    }

    public void Register(IServiceCollection services)
    {
        var messages = MessageCatalog.Load(AppContext.BaseDirectory);
        ValidationSetup.Apply(messages);
        services.AddSingleton(messages);
        services.AddScoped<IRequestValidator, RequestValidator>();
        services.AddSingleton<IPreflightCheck, ValidationPreflightCheck>();
        services.ConfigureHttpJsonOptions(options => PatchFieldJson.Configure(options.SerializerOptions));
        services.PostConfigure<JsonOptions>(options => PatchFieldJson.Configure(options.JsonSerializerOptions));
        services.PostConfigure<ApiBehaviorOptions>(options =>
            options.InvalidModelStateResponseFactory = ControllerValidation.Invalid);
        services.AddOptions<MvcOptions>().Configure<IServiceProvider>((options, provider) =>
            options.Conventions.Add(new ControllerValidation(provider)));
        var validators = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsClass && !type.IsAbstract
                && !type.ContainsGenericParameters && type.IsAssignableTo(typeof(IValidator)));
        foreach (var validator in validators)
        {
            var contracts = validator.GetInterfaces().Where(type => type.IsGenericType
                && type.GetGenericTypeDefinition() == typeof(IValidator<>));
            services.AddScoped(validator);
            foreach (var contract in contracts)
            {
                if (services.Any(service => service.ServiceType == contract))
                    throw new InvalidOperationException($"Duplicate request validator for {contract}.");
                services.AddScoped(contract, provider => provider.GetRequiredService(validator));
            }
            services.AddScoped(provider => (IValidator)provider.GetRequiredService(validator));
        }
    }

    private sealed class ValidationPreflightCheck : IPreflightCheck
    {
        public IEnumerable<string> RequiredKeys =>
            ["http-validation.NotNullValidator", PageQuery.PerPageKey, OffsetPageQuery.PageKey, PageQuery.CursorKey];

        public Task CheckAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            var validators = services.GetServices<IValidator>();
            foreach (var component in validators.SelectMany(validator => validator.CreateDescriptor().Rules).SelectMany(rule => rule.Components))
            {
                component.GetUnformattedErrorMessage();
            }

            return Task.CompletedTask;
        }
    }
}
