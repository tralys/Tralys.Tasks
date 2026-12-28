using System.Reflection;

namespace Tralys.Tasks.Testing;

/// <summary>The await labels a process declares: each a static field of the type that awaits under it.</summary>
public static class AwaitLabelFields
{
    /// <summary>One line per offence across every label the types of <paramref name="process"/> declare; empty is a
    /// pass. The labels of Tralys.Tasks itself always count.</summary>
    /// <param name="process">Every assembly of the process that may declare one.</param>
    /// <param name="budget">How many labels the process may declare: a metrics or profiling back end keeps only so
    /// many series.</param>
    public static IReadOnlyList<string> Violations(IEnumerable<Assembly> process, int budget)
    {
        List<string> found = [];
        var fields = process
            .Where(static assembly => assembly != typeof(TaskLabels).Assembly)
            .SelectMany(TypesOf)
            .SelectMany(LabelsOf)
            .ToList();
        if (fields.Count == 0)
            found.Add("no label is declared, so the gate judged nothing");

        List<(string Field, AwaitLabel Label)> declared = [];
        foreach (var field in fields.Concat(LabelsOf(typeof(TaskLabels))))
        {
            var name = $"{field.DeclaringType?.Name}.{field.Name}";
            if (field.DeclaringType is { ContainsGenericParameters: true })
                found.Add($"{name} is on a generic type, so it cannot be read");
            else if (field.GetValue(null) is AwaitLabel { IsValid: true } label)
                declared.Add((name, label));
            else
                found.Add($"{name} holds no label");
        }

        foreach (var (field, label) in declared)
            if (label == AwaitLabel.Overflow)
                found.Add($"{field} was lost to the intern cap");
            else if (!IsDottedName(label.Name))
                found.Add($"{field}: '{label.Name}' is no dotted metric name");

        found.AddRange(
            declared
                .GroupBy(static each => each.Label.Name, static each => each.Field)
                .Where(static fields => fields.Count() > 1)
                .Select(static fields =>
                    $"{string.Join(" and ", fields)} all declare '{fields.Key}', so their work reads as one series"
                )
        );

        if (declared.Count > budget)
            found.Add($"{declared.Count} labels exceed the process budget of {budget}");

        // The interned table is process-global: every test's own labels land in it too.
        if (AwaitLabel.Count >= AwaitLabel.MaxLabels)
            found.Add($"the interned table is full at {AwaitLabel.MaxLabels}");

        return found;
    }

    // The partial set a failed load leaves would shrink what the gate judges.
    private static Type[] TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            var errors = e
                .LoaderExceptions.OfType<Exception>()
                .Select(static error => error.Message)
                .Distinct(StringComparer.Ordinal);
            throw new InvalidOperationException(
                $"Types in {assembly.GetName().Name} failed to load:\n  "
                    + string.Join("\n  ", errors),
                e
            );
        }
    }

    private static IEnumerable<FieldInfo> LabelsOf(Type type) =>
        type.GetFields(
                BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.Static
                    | BindingFlags.DeclaredOnly
            )
            .Where(static field => field.FieldType == typeof(AwaitLabel));

    private static bool IsDottedName(string name) =>
        name.Split('.') is { Length: > 1 } parts
        && parts.All(static part => part.Length > 0 && part.All(char.IsLetterOrDigit));
}
