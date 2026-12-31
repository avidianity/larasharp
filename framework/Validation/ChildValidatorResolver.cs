using FluentValidation;
using FluentValidation.Validators;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Larasharp.Framework.Validation;

/// <summary>Resolves the underlying child <see cref="IValidator"/> from a FluentValidation <see cref="IChildValidatorAdaptor"/> via its public <c>GetValidator</c> API.</summary>
internal static class ChildValidatorResolver
{
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2075:Target parameter argument does not satisfy DynamicallyAccessedMembersAttribute",
        Justification = "FluentValidation's ChildValidatorAdaptor exposes the public GetValidator method.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2062:Value passed to parameter 'type' of method 'System.Activator.CreateInstance(Type)' can not be statically determined",
        Justification = "The validated model and property types are already rooted by the enclosing validator registration.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2072:Target parameter argument does not satisfy DynamicallyAccessedMembersAttribute",
        Justification = "ValidationContext<T> and validated property types are already rooted by the enclosing validator registration.")]
    public static IValidator? TryGet(IChildValidatorAdaptor adaptor)
    {
        var getValidator = adaptor.GetType().GetMethod("GetValidator", BindingFlags.Instance | BindingFlags.Public);
        if (getValidator is null)
            return null;

        var parameters = getValidator.GetParameters();
        if (parameters.Length != 2 || !parameters[0].ParameterType.IsGenericType)
            return null;

        try
        {
            var contextType = parameters[0].ParameterType;
            var instanceType = contextType.GetGenericArguments()[0];
            var instance = instanceType.IsValueType ? Activator.CreateInstance(instanceType) : null;
            var context = Activator.CreateInstance(contextType, [instance]);
            var valueType = parameters[1].ParameterType;
            var value = valueType.IsValueType ? Activator.CreateInstance(valueType) : null;
            return getValidator.Invoke(adaptor, [context, value]) as IValidator;
        }
        catch (Exception error) when (error is TargetInvocationException or MissingMethodException or MemberAccessException or ArgumentException)
        {
            return null;
        }
    }
}
