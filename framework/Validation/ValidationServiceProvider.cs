using FluentValidation;
using System.Reflection;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Pagination;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Framework.Validation;

public sealed class ValidationServiceProvider(Assembly application) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        var messages = MessageCatalog.Load(AppContext.BaseDirectory);
        ValidationSetup.Apply(messages);
        services.AddSingleton(messages);
        services.AddSingleton<IPreflightCheck, ValidationPreflightCheck>();
        services.PostConfigure<ApiBehaviorOptions>(options =>
            options.InvalidModelStateResponseFactory = ControllerValidation.Invalid);
        services.AddOptions<MvcOptions>().Configure<IServiceProvider>((options, provider) =>
            options.Conventions.Add(new ControllerValidation(provider)));
        var validators = application.GetTypes().Where(type => type.IsClass && !type.IsAbstract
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
