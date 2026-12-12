using System.Reflection;

namespace StateMachine.Avalonia.Tests;

internal static class NodifyLeakScanner
{
    private static readonly string[] ForbiddenNamespacePrefixes = ["Nodify", "Dock"];

    public static IReadOnlyList<string> ScanForLeaks(Assembly assembly) =>
        Scan(assembly, ForbiddenNamespacePrefixes);

    public static IReadOnlyList<string> ScanForNodifyLeaks(Assembly assembly) =>
        Scan(assembly, ["Nodify"]);

    public static IReadOnlyList<string> ScanForDockLeaks(Assembly assembly) =>
        Scan(assembly, ["Dock"]);

    private static IReadOnlyList<string> Scan(Assembly assembly, IReadOnlyCollection<string> forbiddenNamespacePrefixes)
    {
        var leaked = new List<string>();
        foreach (var type in assembly.GetExportedTypes())
            Collect(type, leaked, new HashSet<Type>(), forbiddenNamespacePrefixes);
        return leaked;
    }

    private static bool IsForbidden(Type type, IReadOnlyCollection<string> forbiddenNamespacePrefixes) =>
        type.Namespace is { } ns &&
        forbiddenNamespacePrefixes.Any(prefix =>
            string.Equals(ns, prefix, StringComparison.Ordinal) ||
            ns.StartsWith(prefix + ".", StringComparison.Ordinal));

    private static void Collect(Type type, List<string> leaked, HashSet<Type> visited, IReadOnlyCollection<string> forbiddenNamespacePrefixes)
    {
        if (!visited.Add(type))
            return;

        if (IsForbidden(type, forbiddenNamespacePrefixes))
            leaked.Add(type.FullName ?? type.Name);

        if (type.BaseType is not null && type.BaseType != typeof(object))
            Collect(type.BaseType, leaked, visited, forbiddenNamespacePrefixes);

        foreach (var iface in type.GetInterfaces())
            Collect(iface, leaked, visited, forbiddenNamespacePrefixes);

        foreach (var arg in type.GetGenericArguments())
            Collect(arg, leaked, visited, forbiddenNamespacePrefixes);

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            Collect(property.PropertyType, leaked, visited, forbiddenNamespacePrefixes);
            foreach (var arg in property.PropertyType.GetGenericArguments())
                Collect(arg, leaked, visited, forbiddenNamespacePrefixes);
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Collect(field.FieldType, leaked, visited, forbiddenNamespacePrefixes);

        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            Collect(method.ReturnType, leaked, visited, forbiddenNamespacePrefixes);
            foreach (var parameter in method.GetParameters())
                Collect(parameter.ParameterType, leaked, visited, forbiddenNamespacePrefixes);
        }

        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            foreach (var parameter in constructor.GetParameters())
                Collect(parameter.ParameterType, leaked, visited, forbiddenNamespacePrefixes);

        foreach (var eventInfo in type.GetEvents(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Collect(eventInfo.EventHandlerType ?? typeof(object), leaked, visited, forbiddenNamespacePrefixes);
    }
}
