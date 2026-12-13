using System.Reflection;

namespace StateMachine.Supervisory.Tests;

internal static class SupervisoryLeakScanner
{
    private static readonly string[] ForbiddenNamespacePrefixes = ["Proto"];

    public static IReadOnlyList<string> ScanForProtoActorLeaks(Assembly assembly)
    {
        var leaked = new List<string>();
        var visited = new HashSet<Type>();
        foreach (var type in assembly.GetExportedTypes())
            Collect(type, leaked, visited);
        return leaked;
    }

    private static bool IsForbidden(Type type) =>
        type.Namespace is { } ns &&
        ForbiddenNamespacePrefixes.Any(prefix =>
            string.Equals(ns, prefix, StringComparison.Ordinal) ||
            ns.StartsWith(prefix + ".", StringComparison.Ordinal));

    private static void Collect(Type type, List<string> leaked, HashSet<Type> visited)
    {
        if (!visited.Add(type))
            return;

        if (IsForbidden(type))
            leaked.Add(type.FullName ?? type.Name);

        if (type.BaseType is not null && type.BaseType != typeof(object))
            Collect(type.BaseType, leaked, visited);

        foreach (var iface in type.GetInterfaces())
            Collect(iface, leaked, visited);

        foreach (var arg in type.GetGenericArguments())
            Collect(arg, leaked, visited);

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            Collect(property.PropertyType, leaked, visited);
            foreach (var arg in property.PropertyType.GetGenericArguments())
                Collect(arg, leaked, visited);
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Collect(field.FieldType, leaked, visited);

        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            Collect(method.ReturnType, leaked, visited);
            foreach (var parameter in method.GetParameters())
                Collect(parameter.ParameterType, leaked, visited);
        }

        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            foreach (var parameter in constructor.GetParameters())
                Collect(parameter.ParameterType, leaked, visited);

        foreach (var eventInfo in type.GetEvents(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Collect(eventInfo.EventHandlerType ?? typeof(object), leaked, visited);
    }
}
