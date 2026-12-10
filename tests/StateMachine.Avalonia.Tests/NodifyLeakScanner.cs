using System.Reflection;

namespace StateMachine.Avalonia.Tests;

internal static class NodifyLeakScanner
{
    public static IReadOnlyList<string> ScanForNodifyLeaks(Assembly assembly)
    {
        var leaked = new List<string>();
        foreach (var type in assembly.GetExportedTypes())
            Collect(type, leaked, new HashSet<Type>());
        return leaked;
    }

    private static void Collect(Type type, List<string> leaked, HashSet<Type> visited)
    {
        if (!visited.Add(type))
            return;

        if (type.Namespace?.StartsWith("Nodify", StringComparison.Ordinal) == true)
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