using System.Collections.Concurrent;
using System.Linq.Expressions;

namespace Larasharp.Framework.Validation;

/// <summary>Caches compiled property getter delegates so scoped validators do not recompile expressions per instance.</summary>
internal static class PropertyGetterCache
{
    private static readonly ConcurrentDictionary<(Type Owner, Type Property, string Chain), Delegate> Cache = new();

    public static Func<T, TProperty> GetOrCompile<T, TProperty>(Expression<Func<T, TProperty>> expression)
    {
        if (TryExtractMemberChain(expression.Body, expression.Parameters[0], out var chain))
        {
            var key = (typeof(T), typeof(TProperty), chain);
            return (Func<T, TProperty>)Cache.GetOrAdd(key, _ => expression.Compile());
        }

        return expression.Compile();
    }

    private static bool TryExtractMemberChain(Expression body, ParameterExpression root, out string chain)
    {
        var parts = new List<string>();
        var current = body;
        while (true)
        {
            if (current is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
            {
                parts.Add($"({unary.Type.FullName})");
                current = unary.Operand;
                continue;
            }

            if (current is MemberExpression member && member.Expression is not null)
            {
                parts.Add(member.Member.Name);
                current = member.Expression;
                continue;
            }

            break;
        }

        if (current != root || parts.Count == 0)
        {
            chain = string.Empty;
            return false;
        }

        parts.Reverse();
        chain = string.Join('.', parts);
        return true;
    }
}
