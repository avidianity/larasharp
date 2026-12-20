using FluentValidation;
using System.Reflection;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;

namespace Larasharp.Framework.Validation;

public sealed class ValidationServiceProvider(Assembly application) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        var messages = MessageCatalog.Load(AppContext.BaseDirectory);
        ValidationSetup.Apply(messages);
        services.AddSingleton(messages);
        var validators = application.GetTypes().Where(type => type.IsClass && !type.IsAbstract
            && !type.ContainsGenericParameters && type.IsAssignableTo(typeof(IValidator)));
        foreach (var validator in validators)
        {
            var contracts = validator.GetInterfaces().Where(type => type.IsGenericType
                && type.GetGenericTypeDefinition() == typeof(IValidator<>));
            services.AddSingleton(validator);
            foreach (var contract in contracts)
            {
                if (services.Any(service => service.ServiceType == contract))
                    throw new InvalidOperationException($"Duplicate request validator for {contract}.");
                services.AddSingleton(contract, provider => provider.GetRequiredService(validator));
            }
            services.AddSingleton(provider => (IValidator)provider.GetRequiredService(validator));
        }
    }
}
