using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Checkup.Tests.Support;

/// <summary>Who uses whom in the built program. How a call is written, over how many lines or under which other name, makes no difference here.</summary>
internal static class Calls
{
    /// <param name="By">The type in a file of ours, also when the call stands in something that the compiler made of it.</param>
    /// <param name="Member">A method or a field of ours, "Type.Name". Making one is ".ctor".</param>
    public sealed record Use(string By, string Member);

    private static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes)
        .GetFields()
        .Select(f => f.GetValue(null))
        .OfType<OpCode>()
        .ToDictionary(c => (ushort)c.Value);

    public static IReadOnlyList<Use> All()
    {
        using var file = new PEReader(File.OpenRead(typeof(Program).Assembly.Location));
        var it = file.GetMetadataReader();
        string NameOf(TypeDefinitionHandle type)
        {
            while (it.GetTypeDefinition(type).GetDeclaringType() is { IsNil: false } outer)
            {
                type = outer;
            }

            return it.GetString(it.GetTypeDefinition(type).Name);
        }
        var found = new HashSet<Use>();
        foreach (
            var method in it.MethodDefinitions.Select(it.GetMethodDefinition).Where(m => m.RelativeVirtualAddress != 0)
        )
        {
            foreach (var token in Tokens(file.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!))
            {
                var handle = MetadataTokens.EntityHandle(token);
                if (handle.Kind == HandleKind.MethodSpecification)
                {
                    handle = it.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
                }

                var (type, name) = handle.Kind switch
                {
                    HandleKind.MethodDefinition when it.GetMethodDefinition((MethodDefinitionHandle)handle) is var m =>
                        (m.GetDeclaringType(), m.Name),
                    HandleKind.FieldDefinition when it.GetFieldDefinition((FieldDefinitionHandle)handle) is var f => (
                        f.GetDeclaringType(),
                        f.Name
                    ),
                    _ => default,
                };
                if (!type.IsNil && NameOf(method.GetDeclaringType()) is var by && by != NameOf(type))
                {
                    found.Add(new(by, $"{NameOf(type)}.{it.GetString(name)}"));
                }
            }
        }

        Assert.True(found.Count > 1000, $"only {found.Count} uses");
        return [.. found];
    }

    private static IEnumerable<int> Tokens(byte[] code)
    {
        for (var at = 0; at < code.Length; )
        {
            var op = code[at] == 0xFE ? Codes[(ushort)(0xFE00 | code[at + 1])] : Codes[code[at]];
            at += op.Size;
            if (op.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineTok)
            {
                yield return BitConverter.ToInt32(code, at);
            }

            at += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(code, at),
                _ => 4,
            };
        }
    }
}
