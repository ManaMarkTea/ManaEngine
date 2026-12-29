using System.Reflection;
using System.Runtime.CompilerServices;

namespace Mana.Code.Automation
{
    /// <summary>
    /// What holds the managed memory: every object that can be reached from the given roots and the engine's and games'
    /// static fields, its size counted against the field that first led to it. For scripts and tests; it walks by
    /// reflection and takes seconds.
    /// </summary>
    public static class ManaMemoryCensus
    {
        /// <summary>The bytes behind one field, and how many objects.</summary>
        public sealed record Holder(string Field, long Bytes, int Objects);

        private const int ObjectHeader = 16;
        private const int ArrayHeader = 24;

        private sealed record Shape(int Size, (FieldInfo Field, string Name)[] References);

        public static List<Holder> Take(params object?[] roots)
        {
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var shapes = new Dictionary<Type, Shape>();
            var totals = new Dictionary<string, (long Bytes, int Objects)>(StringComparer.Ordinal);
            var open = new Stack<(object Value, string Field)>();

            void Found(object? value, string field)
            {
                if (value is null or Type or MemberInfo or Assembly or Thread or Pointer or WeakReference || !seen.Add(value))
                {
                    return;
                }
                open.Push((value, field));
            }

            foreach (var root in roots)
            {
                Found(root, "root");
            }
            foreach (var type in AppDomain.CurrentDomain.GetAssemblies().Where(Ours).SelectMany(Types))
            {
                if (type.ContainsGenericParameters)
                {
                    continue;
                }
                foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (field.IsLiteral || !MayRefer(field.FieldType) || field.FieldType.IsByRefLike)
                    {
                        continue;
                    }
                    try
                    {
                        Found(field.GetValue(null), $"static {Name(type)}.{field.Name}");
                    }
                    catch (Exception error) when (error is TargetInvocationException or TypeInitializationException or NotSupportedException)
                    {
                        // A static that cannot be made here holds nothing.
                    }
                }
            }

            while (open.TryPop(out var next))
            {
                var (value, field) = next;
                var type = value.GetType();
                long bytes;
                if (value is string text)
                {
                    bytes = 22 + text.Length * 2;
                }
                else if (value is Array array)
                {
                    var element = type.GetElementType()!;
                    bytes = ArrayHeader + array.LongLength * SizeOf(element);
                    if (!element.IsPointer && MayRefer(element))
                    {
                        foreach (var item in array)
                        {
                            Look(item, element.IsValueType, field);
                        }
                    }
                }
                else
                {
                    bytes = ObjectHeader + ShapeOf(type).Size;
                    Look(value, inline: true, field);
                }
                totals.TryGetValue(field, out var total);
                totals[field] = (total.Bytes + bytes, total.Objects + 1);
            }
            return totals.Select(pair => new Holder(pair.Key, pair.Value.Bytes, pair.Value.Objects)).OrderByDescending(holder => holder.Bytes).ToList();

            // The fields of an object, or of a struct held inside one.
            void Look(object? item, bool inline, string from)
            {
                if (item == null)
                {
                    return;
                }
                if (!inline)
                {
                    Found(item, from);
                    return;
                }
                foreach (var (reference, name) in ShapeOf(item.GetType()).References)
                {
                    var held = reference.GetValue(item);
                    // A collection's own array belongs to whoever has the collection.
                    var called = name;
                    if (item.GetType().Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
                    {
                        called = from;
                    }
                    Look(held, reference.FieldType.IsValueType, called);
                }
            }

            Shape ShapeOf(Type type)
            {
                if (shapes.TryGetValue(type, out var shape))
                {
                    return shape;
                }
                var size = 0;
                var references = new List<(FieldInfo, string)>();
                for (var at = type; at != null && at != typeof(object); at = at.BaseType)
                {
                    foreach (var field in at.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        size += SizeOf(field.FieldType);
                        if (MayRefer(field.FieldType) && !field.FieldType.IsByRefLike)
                        {
                            references.Add((field, $"{Name(at)}.{field.Name}"));
                        }
                    }
                }
                shape = new Shape(size, references.ToArray());
                shapes[type] = shape;
                return shape;
            }

            int SizeOf(Type type)
            {
                if (!type.IsValueType || type.IsByRefLike)
                {
                    return IntPtr.Size;
                }
                return (int)Size.MakeGenericMethod(type).Invoke(null, null)!;
            }
        }

        private static readonly MethodInfo Size = typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!;
        private static readonly Dictionary<Type, bool> Refers = new();

        private static bool MayRefer(Type type)
        {
            if (type.IsPointer || type.IsPrimitive || type.IsEnum || type.IsFunctionPointer)
            {
                return false;
            }
            if (!type.IsValueType)
            {
                return true;
            }
            lock (Refers)
            {
                if (!Refers.TryGetValue(type, out var refers))
                {
                    refers = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Any(field => MayRefer(field.FieldType));
                    Refers[type] = refers;
                }
                return refers;
            }
        }

        private static bool Ours(Assembly assembly) => assembly.GetName().Name is { } name
            && !name.StartsWith("System", StringComparison.Ordinal) && !name.StartsWith("Microsoft", StringComparison.Ordinal);

        private static IEnumerable<Type> Types(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException error)
            {
                return error.Types.OfType<Type>();
            }
        }

        private static string Name(Type type)
        {
            if (type.DeclaringType is { } outer)
            {
                return $"{Name(outer)}.{type.Name}";
            }
            return type.Name;
        }
    }
}
