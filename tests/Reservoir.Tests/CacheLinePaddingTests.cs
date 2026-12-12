using System.Reflection;
using System.Reflection.Emit;

namespace Reservoir.Tests;

public class CacheLinePaddingTests
{
    private const int CacheLineSize = 64;

    [Test]
    [Arguments(typeof(StripedObjectStore<object>), "PaddedStripe")]
    public async Task PaddedNestedTypesOccupyAtLeastTwoCacheLinesBeyondTheirFields(
        Type declaringType,
        string nestedTypeName)
    {
        Type paddedType = GetPaddedNestedType(declaringType, nestedTypeName);
        Func<object> create = paddedType.GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null,
            [typeof(int)],
            null) is { } capacityConstructor
            ? () => capacityConstructor.Invoke([1])
            : () => Activator.CreateInstance(paddedType, nonPublic: true)!;

        await AssertPaddedAllocation(paddedType, create);
    }

    [Test]
    public async Task PaddedLeaseStateOccupiesAtLeastTwoCacheLinesBeyondItsFields()
    {
        await AssertPaddedAllocation(
                typeof(PaddedScopedPoolLeaseState),
                static () => new PaddedScopedPoolLeaseState());
    }

    [Test]
    public async Task StripeFieldGroupsDoNotShareACacheLine()
    {
        Type paddedType = GetPaddedNestedType(typeof(StripedObjectStore<object>), "PaddedStripe");
        object stripe = paddedType
            .GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(int)], null)!
            .Invoke([64]);

        // Readers of the ring description, the direct slot, the head end, and the tail end
        // must not invalidate each other's lines.
        string[][] groups =
        [
            ["Cells", "Mask", "Capacity"],
            ["FastItem"],
            ["Head", "CachedTail"],
            ["Tail", "CachedHead"],
        ];

        var offsets = new Dictionary<string, long>();
        foreach (string name in groups.SelectMany(static group => group))
        {
            offsets[name] = GetFieldOffset(stripe, FindField(paddedType, name));
        }

        var violations = new List<string>();
        for (int i = 0; i < groups.Length; i++)
        {
            for (int j = i + 1; j < groups.Length; j++)
            {
                foreach (string first in groups[i])
                {
                    foreach (string second in groups[j])
                    {
                        long distance = Math.Abs(offsets[first] - offsets[second]);
                        if (distance < CacheLineSize)
                        {
                            violations.Add($"{first}@{offsets[first]} and {second}@{offsets[second]}");
                        }
                    }
                }
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    private static FieldInfo FindField(Type type, string name)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            FieldInfo? field = current.GetField(
                name,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (field is not null)
            {
                return field;
            }
        }

        throw new MissingFieldException(type.FullName, name);
    }

    // Byte offset of an instance field from the start of the object's field data: the difference
    // of two interior references to the same object, taken while both are GC-tracked.
    private static long GetFieldOffset(object instance, FieldInfo field)
    {
        var method = new DynamicMethod(
            "FieldOffset",
            typeof(long),
            [typeof(object)],
            typeof(CacheLinePaddingTests).Module,
            skipVisibility: true);
        ILGenerator il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, field.DeclaringType!);
        il.Emit(OpCodes.Ldflda, field);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, typeof(RuntimeHelpersAccessor).GetMethod(nameof(RuntimeHelpersAccessor.FirstByte))!);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Ret);
        return ((Func<object, long>)method.CreateDelegate(typeof(Func<object, long>)))(instance);
    }

    // A nested type of a constructed generic type comes back as its open definition.
    private static Type GetPaddedNestedType(Type declaringType, string nestedTypeName)
    {
        return declaringType
                .GetGenericTypeDefinition()
                .GetNestedType(nestedTypeName, BindingFlags.NonPublic)!
                .MakeGenericType(declaringType.GetGenericArguments());
    }

    private static async Task AssertPaddedAllocation(Type paddedType, Func<object> create)
    {
        int fieldBytes = 0;
        for (Type? type = paddedType; type is not null; type = type.BaseType)
        {
            foreach (FieldInfo field in type.GetFields(
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
                | BindingFlags.DeclaredOnly))
            {
                if (field.FieldType == typeof(CacheLinePad)
                    || field.Name == "_leadingPad"
                    || field.Name == "_trailingPad")
                {
                    continue;
                }

                fieldBytes += field.FieldType.IsValueType
                    ? Math.Max(IntPtr.Size, System.Runtime.InteropServices.Marshal.SizeOf(
                        field.FieldType == typeof(bool) ? typeof(byte) : field.FieldType))
                    : IntPtr.Size;
            }
        }

        const int Samples = 256;
        object[] keep = new object[Samples];
        _ = create();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Samples; i++)
        {
            keep[i] = create();
        }

        long allocatedPerObject = (GC.GetAllocatedBytesForCurrentThread() - before) / Samples;
        GC.KeepAlive(keep);

        // Header, leading pad, the hot fields, then a trailing pad.
        int minimumSize = IntPtr.Size + CacheLineSize + fieldBytes + CacheLineSize;
        await Assert.That(allocatedPerObject).IsGreaterThanOrEqualTo(minimumSize);
    }

    private static class RuntimeHelpersAccessor
    {
        // Reinterpreting any object as RawData gives a reference to the start of its field data,
        // the base every field offset is measured from.
        public static ref byte FirstByte(object instance)
        {
            return ref System.Runtime.CompilerServices.Unsafe.As<RawData>(instance).Data;
        }
    }

    private sealed class RawData
    {
        public byte Data;
    }
}
