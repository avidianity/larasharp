using System.Collections.Frozen;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Larasharp.Framework.Testing.Runner.Tasks;

internal static class TiaIlInjector
{
    private static readonly FrozenDictionary<Code, OpCode> ShortToLongBranches = new Dictionary<Code, OpCode>
    {
        [Code.Br_S] = OpCodes.Br,
        [Code.Brfalse_S] = OpCodes.Brfalse,
        [Code.Brtrue_S] = OpCodes.Brtrue,
        [Code.Beq_S] = OpCodes.Beq,
        [Code.Bge_S] = OpCodes.Bge,
        [Code.Bgt_S] = OpCodes.Bgt,
        [Code.Ble_S] = OpCodes.Ble,
        [Code.Blt_S] = OpCodes.Blt,
        [Code.Bne_Un_S] = OpCodes.Bne_Un,
        [Code.Bge_Un_S] = OpCodes.Bge_Un,
        [Code.Bgt_Un_S] = OpCodes.Bgt_Un,
        [Code.Ble_Un_S] = OpCodes.Ble_Un,
        [Code.Blt_Un_S] = OpCodes.Blt_Un,
        [Code.Leave_S] = OpCodes.Leave,
    }.ToFrozenDictionary();

    private static readonly FrozenSet<string> InterceptedFileReadMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "ReadAllText",
        "ReadAllTextAsync",
        "ReadAllBytes",
        "ReadAllBytesAsync",
        "ReadAllLines",
        "ReadAllLinesAsync",
        "ReadLines",
        "ReadLinesAsync",
        "OpenRead",
        "OpenText",
        "Open",
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static void InjectEntryProbe(MethodDefinition method, int fileId, MethodReference hitMethod)
    {
        var body = method.Body;
        WidenShortBranches(body);

        var il = body.GetILProcessor();
        var first = body.Instructions[0];
        il.InsertBefore(first, il.Create(OpCodes.Ldc_I4, fileId));
        il.InsertBefore(first, il.Create(OpCodes.Call, hitMethod));
    }

    internal static void InjectCctorHook(
        MethodDefinition method,
        int fileId,
        MethodReference enterMethod,
        MethodReference leaveMethod)
    {
        var body = method.Body;
        WidenShortBranches(body);

        var il = body.GetILProcessor();
        var originalFirst = body.Instructions[0];

        var leaveCall = il.Create(OpCodes.Call, leaveMethod);
        var endFinally = il.Create(OpCodes.Endfinally);
        var finalRet = il.Create(OpCodes.Ret);

        for (var i = 0; i < body.Instructions.Count; i++)
        {
            var instruction = body.Instructions[i];
            if (instruction.OpCode == OpCodes.Ret)
            {
                instruction.OpCode = OpCodes.Leave;
                instruction.Operand = finalRet;
            }
        }

        il.InsertBefore(originalFirst, il.Create(OpCodes.Ldc_I4, fileId));
        il.InsertBefore(originalFirst, il.Create(OpCodes.Call, enterMethod));

        il.Append(leaveCall);
        il.Append(endFinally);
        il.Append(finalRet);

        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = originalFirst,
            TryEnd = leaveCall,
            HandlerStart = leaveCall,
            HandlerEnd = finalRet,
        });
    }

    internal static int InjectFileReadInterceptions(MethodDefinition method, MethodReference trackFileReadMethod)
    {
        var body = method.Body;
        var targets = new List<(Instruction Call, MethodReference Callee)>();
        foreach (var instruction in body.Instructions)
        {
            if (instruction.OpCode != OpCodes.Call || instruction.Operand is not MethodReference callee)
                continue;

            if (IsInterceptedFileRead(callee))
                targets.Add((instruction, callee));
        }

        if (targets.Count == 0)
            return 0;

        WidenShortBranches(body);
        var il = body.GetILProcessor();
        foreach (var (call, callee) in targets)
        {
            if (callee.Parameters.Count == 1)
            {
                il.InsertBefore(call, il.Create(OpCodes.Call, trackFileReadMethod));
                continue;
            }

            var secondArgType = method.Module.ImportReference(callee.Parameters[1].ParameterType);
            var secondArgLocal = new VariableDefinition(secondArgType);
            body.Variables.Add(secondArgLocal);
            body.InitLocals = true;

            il.InsertBefore(call, il.Create(OpCodes.Stloc, secondArgLocal));
            il.InsertBefore(call, il.Create(OpCodes.Call, trackFileReadMethod));
            il.InsertBefore(call, il.Create(OpCodes.Ldloc, secondArgLocal));
        }

        return targets.Count;
    }

    internal static void WidenShortBranches(MethodBody body)
    {
        foreach (var instruction in body.Instructions)
        {
            if (ShortToLongBranches.TryGetValue(instruction.OpCode.Code, out var widened))
                instruction.OpCode = widened;
        }
    }

    private static bool IsInterceptedFileRead(MethodReference callee) =>
        string.Equals(callee.DeclaringType?.FullName, "System.IO.File", StringComparison.Ordinal)
        && InterceptedFileReadMethods.Contains(callee.Name)
        && callee.Parameters.Count is 1 or 2
        && string.Equals(callee.Parameters[0].ParameterType.FullName, "System.String", StringComparison.Ordinal);
}
