using Meety.Nexus.Server.Hosting;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Meety.Nexus.UnitTests;

/// <summary>The server is one project, so the compiler does not keep its folders apart. This does.</summary>
public sealed class FolderDependencyTests
{
    private const string Root = "Meety.Nexus.Server";

    /// <summary>Folder and what it must not use. A new folder needs a line here.</summary>
    private static readonly Dictionary<string, string[]> Forbidden = new(StringComparer.Ordinal)
    {
        ["Accounts"] = ["ClientApi", "AdminApi", "Administration", "Notifications"],
        ["Calls"] = ["ClientApi", "AdminApi", "Administration", "Events", "Meetings", "Notifications"],
        ["Events"] = ["ClientApi", "AdminApi", "Administration", "Calls", "Notifications"],
        ["Meetings"] = ["ClientApi", "AdminApi", "Administration", "Notifications"],
        ["Messaging"] = ["ClientApi", "AdminApi", "Administration", "Calls", "Events", "Meetings", "Mail", "Notifications"],
        ["Notifications"] = ["ClientApi", "AdminApi", "Administration", "Events", "Meetings", "Mail"],
        ["Mail"] = ["Accounts", "Calls", "Events", "Meetings", "Notifications", "Storage", "ClientApi", "AdminApi", "Administration"],
        ["ClientApi"] = ["AdminApi", "Administration"],
        ["Administration"] = ["ClientApi"],
        ["AdminApi"] = ["ClientApi"],
        ["Storage"] = ["Accounts", "Calls", "Events", "Files", "Meetings", "Mail", "Messaging", "Notifications", "ClientApi", "AdminApi", "Administration"],
        ["Files"] = ["Accounts", "Calls", "Events", "Meetings", "Mail", "Messaging", "Notifications", "Storage", "ClientApi", "AdminApi", "Administration", "Hosting"],
        ["Diagnostics"] = ["ClientApi", "AdminApi", "Administration"],
        ["Discovery"] = ["Accounts", "Calls", "Events", "Files", "Meetings", "Mail", "Messaging", "Notifications", "Storage", "ClientApi", "AdminApi", "Administration"],
        ["Hosting"] = [],
    };

    [Fact]
    public void Folders_UseOnlyWhatTheyMay()
    {
        List<string> violations = [];
        foreach ((string from, string to) in Dependencies())
        {
            string? folder = Folder(from);
            string? used = Folder(to);
            if (folder is null || used is null || folder == used)
            {
                continue;
            }

            Assert.True(Forbidden.ContainsKey(folder), $"Folder {folder} has no rule.");
            if (Forbidden[folder].Contains(used))
            {
                violations.Add($"{from} uses {to}");
            }
        }

        Assert.Empty(violations.Distinct());
    }

    /// <summary>Proves that the check sees something: method bodies, also of asynchronous methods.</summary>
    [Fact]
    public void Dependencies_IncludeUseInsideAsynchronousMethods() =>
        Assert.Contains(Dependencies(), pair => pair.From.StartsWith($"{Root}.Hosting.NexusServer", StringComparison.Ordinal)
            && pair.To == $"{Root}.Storage.DatabaseOwner");

    private static string? Folder(string type)
    {
        string[] parts = type.Split('.');
        return type.StartsWith(Root + ".", StringComparison.Ordinal) && parts.Length > 4 ? parts[3] : null;
    }

    private static HashSet<(string From, string To)> Dependencies()
    {
        using ModuleDefinition module = ModuleDefinition.ReadModule(typeof(NexusServer).Assembly.Location);
        HashSet<(string, string)> found = [];
        foreach (TypeDefinition type in module.GetTypes())
        {
            string from = Outer(type);
            Use(type.BaseType);
            foreach (InterfaceImplementation implemented in type.Interfaces)
            {
                Use(implemented.InterfaceType);
            }

            foreach (FieldDefinition field in type.Fields)
            {
                Use(field.FieldType);
            }

            foreach (MethodDefinition method in type.Methods)
            {
                UseMethod(method);
                foreach (Instruction instruction in method.HasBody ? method.Body.Instructions : [])
                {
                    switch (instruction.Operand)
                    {
                        case TypeReference used: Use(used); break;
                        case FieldReference used: Use(used.DeclaringType); Use(used.FieldType); break;
                        case MethodReference used: UseMethod(used); break;
                    }
                }
            }

            void UseMethod(MethodReference method)
            {
                Use(method.DeclaringType);
                Use(method.ReturnType);
                foreach (ParameterDefinition parameter in method.Parameters)
                {
                    Use(parameter.ParameterType);
                }

                foreach (TypeReference argument in method is GenericInstanceMethod generic ? generic.GenericArguments : [])
                {
                    Use(argument);
                }
            }

            void Use(TypeReference? used)
            {
                if (used is null)
                {
                    return;
                }

                found.Add((from, Outer(used.GetElementType())));
                foreach (TypeReference argument in used is GenericInstanceType generic ? generic.GenericArguments : [])
                {
                    Use(argument);
                }
            }
        }

        return found;
    }

    private static string Outer(TypeReference type)
    {
        while (type.DeclaringType is not null)
        {
            type = type.DeclaringType;
        }

        return type.FullName;
    }
}
