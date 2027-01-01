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

    internal static void WidenShortBranches(MethodBody body)
    {
        foreach (var instruction in body.Instructions)
        {
            if (ShortToLongBranches.TryGetValue(instruction.OpCode.Code, out var widened))
                instruction.OpCode = widened;
        }
    }
}
