using Larasharp.Framework.Events.Contracts;
using System.Reflection;

namespace Larasharp.Framework.Events;

internal static class ListenerTypes
{
    public static IEnumerable<Type> EventsOf(Type type) =>
        type.GetInterfaces()
            .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IListener<>))
            .Select(contract => contract.GetGenericArguments()[0]);

    public static Task InvokeAsync(object listener, Type handled, object value, CancellationToken cancellationToken)
    {
        var method = typeof(IListener<>).MakeGenericType(handled).GetMethod(nameof(IListener<>.HandleAsync))!;
        try
        {
            return (Task)method.Invoke(listener, [value, cancellationToken])!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception.InnerException);
            throw;
        }
    }
}
