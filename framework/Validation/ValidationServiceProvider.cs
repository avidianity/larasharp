using FluentValidation;
using System.Reflection;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;
using Larasharp.Framework.Validation.Validators;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        services.TryAddSingleton<IPasswordBreachChecker, HibpPasswordBreachChecker>();
        services.TryAddSingleton<IDnsRecordChecker, SystemDnsRecordChecker>();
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
            var isService = services.GetService<IServiceProviderIsService>();
            var visited = new HashSet<IValidator>(ReferenceEqualityComparer.Instance);
            foreach (var validator in services.GetServices<IValidator>())
            {
                InspectValidator(services, isService, validator, visited);
            }

            return Task.CompletedTask;
        }

        private static void InspectValidator(
            IServiceProvider services,
            IServiceProviderIsService? isService,
            IValidator validator,
            HashSet<IValidator> visited)
        {
            if (!visited.Add(validator)) return;

            foreach (var component in validator.CreateDescriptor().Rules.SelectMany(rule => rule.Components))
            {
                component.GetUnformattedErrorMessage();
                InspectPropertyValidator(services, isService, component.Validator, visited);
            }
        }

        private static void InspectPropertyValidator(
            IServiceProvider services,
            IServiceProviderIsService? isService,
            FluentValidation.Validators.IPropertyValidator validator,
            HashSet<IValidator> visited)
        {
            EnsureRequiredService(services, isService, validator);
            if (validator is IPreflightInspectable inspectable)
            {
                foreach (var nested in inspectable.GetNestedValidators())
                {
                    InspectValidator(services, isService, nested, visited);
                }

                InspectDescriptors(services, isService, inspectable.GetNestedDescriptors());
            }

            if (validator is FluentValidation.Validators.IChildValidatorAdaptor adaptor
                && TryGetChildValidator(adaptor) is { } child)
            {
                InspectValidator(services, isService, child, visited);
            }
        }

        private static void InspectDescriptors(
            IServiceProvider services,
            IServiceProviderIsService? isService,
            IEnumerable<object> descriptors)
        {
            foreach (var descriptor in descriptors)
            {
                switch (descriptor)
                {
                    case ExistsRule or UniqueRule:
                        EnsureServiceRegistered(services, isService, typeof(IDatabaseRuleChecker), ((RuleDescriptor)descriptor).Name);
                        break;
                    case NamedRule named when named.Name is "exists" or "unique":
                        EnsureServiceRegistered(services, isService, typeof(IDatabaseRuleChecker), named.Name);
                        break;
                    case NamedRule named when named.Name == "current_password":
                        EnsureServiceRegistered(services, isService, typeof(ICurrentPasswordVerifier), named.Name);
                        break;
                    case ForEachRule forEach:
                        InspectDescriptors(services, isService, forEach.ItemRules);
                        break;
                    case AnyOfRule anyOf:
                        InspectDescriptors(services, isService, anyOf.Branches.SelectMany(static b => b));
                        break;
                    case WhenRule whenRule:
                        InspectDescriptors(services, isService, whenRule.ThenRules);
                        InspectDescriptors(services, isService, whenRule.OtherwiseRules);
                        break;
                }
            }
        }

        private static IValidator? TryGetChildValidator(FluentValidation.Validators.IChildValidatorAdaptor adaptor) =>
            adaptor.GetType().GetField("_validator", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(adaptor) as IValidator;

        private static void EnsureRequiredService(
            IServiceProvider services,
            IServiceProviderIsService? isService,
            FluentValidation.Validators.IPropertyValidator validator)
        {
            var type = validator.GetType();
            if (!type.IsGenericType) return;

            var def = type.GetGenericTypeDefinition();
            var required = def == typeof(CurrentPasswordRuleValidator<,>) ? typeof(ICurrentPasswordVerifier)
                : def == typeof(DatabaseExistenceValidator<,>) ? typeof(IDatabaseRuleChecker)
                : null;
            if (required is not null)
            {
                EnsureServiceRegistered(services, isService, required, validator.Name);
            }
        }

        private static void EnsureServiceRegistered(
            IServiceProvider services,
            IServiceProviderIsService? isService,
            Type required,
            string ruleName)
        {
            var registered = isService?.IsService(required) ?? services.GetService(required) is not null;
            if (!registered)
            {
                throw new InvalidOperationException(
                    $"Registered validator uses '{ruleName}', which requires '{required.Name}' to be registered.");
            }
        }
    }
}
