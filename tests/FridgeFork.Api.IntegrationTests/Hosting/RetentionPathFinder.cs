using System.Reflection;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// Diagnostics, off unless <c>FRIDGEFORK_TESTS_LEAKPATH=1</c>: finds how a disposed API host is still reachable, by a
/// breadth-first walk of the object graph from every static field of every loaded assembly (reflection, including private
/// fields), and returns the shortest chain of "type.field" hops to the first factory that is still alive. Roots the
/// runtime keeps outside managed statics (timers, GC handles, thread stacks) cannot be seen this way; if no chain is found
/// that itself narrows the cause.
/// </summary>
internal static class RetentionPathFinder
{
    public const string EnableVariable = "FRIDGEFORK_TESTS_LEAKPATH";

    private const BindingFlags AllFields = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public static string? FindPath(Func<object, bool> isTarget, TimeSpan budget)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var parent = new Dictionary<object, (object? From, string Via)>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();

        void Enqueue(object value, object? from, string via)
        {
            if (parent.TryAdd(value, (from, via)))
            {
                queue.Enqueue(value);
            }
        }

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            foreach (var type in TypesOf(assembly))
            {
                foreach (var field in SafeFields(type).Where(f => f.IsStatic && !f.IsLiteral && Follow(f.FieldType)))
                {
                    var value = SafeGet(field, null);
                    if (value is not null && Follow(value.GetType()))
                    {
                        Enqueue(value, null, $"static {type.FullName}.{field.Name}");
                    }
                }
            }
        }

        while (queue.Count > 0 && clock.Elapsed < budget)
        {
            var current = queue.Dequeue();
            if (isTarget(current))
            {
                return Describe(parent, current);
            }

            var type = current.GetType();
            if (current is Array array)
            {
                if (!type.GetElementType()!.IsPrimitive)
                {
                    var index = 0;
                    foreach (var element in array)
                    {
                        if (element is not null && Follow(element.GetType()))
                        {
                            Enqueue(element, current, $"[{index}]");
                        }

                        index++;
                    }
                }

                continue;
            }

            for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
            {
                foreach (var field in SafeFields(t).Where(f => !f.IsStatic && Follow(f.FieldType)))
                {
                    var value = SafeGet(field, current);
                    if (value is not null && Follow(value.GetType()))
                    {
                        Enqueue(value, current, $"{t.Name}.{field.Name}");
                    }
                }
            }
        }

        return null;
    }

    private static string Describe(Dictionary<object, (object? From, string Via)> parent, object found)
    {
        var hops = new List<string>();
        for (object? at = found; at is not null && hops.Count < 60;)
        {
            var (from, via) = parent[at];
            if (at.GetType().Name == "TimerQueueTimer")
            {
                var due = at.GetType().GetField("_dueTime", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(at);
                var period = at.GetType().GetField("_period", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(at);
                hops.Add($"{via} (TimerQueueTimer; dueTime {due} ms, period {period} ms)");
                at = from;
                continue;
            }

            if (at.GetType() is { IsGenericType: true } generic && generic.Name.StartsWith("AsyncStateMachineBox", StringComparison.Ordinal))
            {
                // The compiler-generated state machine names the async method that is still waiting.
                var machine = generic.GetGenericArguments().Last();
                hops.Add($"{via} (AsyncStateMachineBox of {machine.DeclaringType?.FullName}.{machine.Name})");
                at = from;
                continue;
            }

            hops.Add(at is Microsoft.Extensions.Hosting.BackgroundService worker
                ? $"{via} ({at.GetType().Name}; ExecuteTask.Status = {worker.ExecuteTask?.Status.ToString() ?? "none"})"
                : $"{via} ({at.GetType().Name})");
            at = from;
        }

        hops.Reverse();
        return string.Join("\n    -> ", hops);
    }

    // Reference-bearing types worth walking: not strings, primitives, enums, pointers or the reflection/metadata objects
    // that lead to everything.
    private static bool Follow(Type type) =>
        !type.IsPrimitive && !type.IsEnum && !type.IsPointer && !type.IsByRef && type != typeof(string)
        && !typeof(MemberInfo).IsAssignableFrom(type) && !typeof(Assembly).IsAssignableFrom(type) && !typeof(Module).IsAssignableFrom(type)
        && type != typeof(IntPtr) && type != typeof(UIntPtr) && !typeof(System.Runtime.InteropServices.SafeHandle).IsAssignableFrom(type)
        && !type.IsGenericTypeDefinition && !type.IsGenericParameter;

    private static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
        catch (Exception e) when (e is NotSupportedException or FileNotFoundException or FileLoadException)
        {
            return [];
        }
    }

    private static FieldInfo[] SafeFields(Type type)
    {
        try
        {
            return type.ContainsGenericParameters ? [] : type.GetFields(AllFields);
        }
        catch (Exception e) when (e is NotSupportedException or TypeLoadException or FileNotFoundException)
        {
            return [];
        }
    }

    private static object? SafeGet(FieldInfo field, object? instance)
    {
        try
        {
            return field.GetValue(instance);
        }
        catch (Exception e) when (e is TargetInvocationException or TypeInitializationException or NotSupportedException or InvalidOperationException or ArgumentException or TypeLoadException)
        {
            return null;
        }
    }
}
