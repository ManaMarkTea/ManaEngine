using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text;

namespace ManaNetGenerator;

[Generator]
public sealed class NetGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var classes = context.SyntaxProvider.CreateSyntaxProvider(
            (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
            (ctx, _) => ctx.SemanticModel.GetDeclaredSymbol(ctx.Node) as INamedTypeSymbol)
            .Where(type => type?.BaseType?.ToDisplayString() == "Mana.Code.Networking.ManaNetObject");
        context.RegisterSourceOutput(classes, (output, type) => Generate(output, type!));
    }

    private static string Codec(ITypeSymbol type) => type.ToDisplayString() switch
    {
        "int" => "Int", "uint" => "UInt", "long" => "Long", "ushort" => "UShort",
        "byte" => "Byte", "bool" => "Bool", "float" => "Float", "double" => "Double",
        "string" => "String", "System.Numerics.Vector2" => "Vector2",
        "System.Numerics.Vector3" => "Vector3", "System.Numerics.Quaternion" => "Quaternion",
        _ when type.TypeKind == TypeKind.Enum && ((INamedTypeSymbol)type).EnumUnderlyingType?.SpecialType == SpecialType.System_Int32 => "Int",
        _ => ""
    };

    private static void Generate(SourceProductionContext output, INamedTypeSymbol type)
    {
        var members = new StringBuilder();
        var register = new StringBuilder();
        var index = 0;
        var rpc = 0;
        foreach (var symbol in type.GetMembers().OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                var kind = attribute.AttributeClass?.ToDisplayString();
                var name = symbol.Name;
                if (kind == "Mana.Code.Networking.ReplicatedAttribute" && symbol is IPropertySymbol property)
                {
                    var t = property.Type;
                    var codec = Codec(t);
                    if (codec == "" || index >= 64 || property.DeclaredAccessibility != Accessibility.Public || !property.IsPartialDefinition)
                    {
                        Error(symbol, "Use a public partial property of a supported network type (up to 64 fields).");
                        return;
                    }
                    var callback = attribute.NamedArguments.FirstOrDefault(a => a.Key == "OnChanged").Value.Value as string;
                    var owner = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Authority").Value.Value is 1;
                    var changed = callback ?? "null";
                    members.AppendLine($"public partial {t} {name} {{ get => field; set => SetNet(ref field, value, {index}, {changed}); }} = default!;");
                    register.AppendLine($"Field<{t}>(\"{name}\", {owner.ToString().ToLowerInvariant()}, (w,v) => w.Write{codec}(({WireType(t)})v), r => ({t})r.Read{codec}(), () => {name}, v => {name} = v);");
                    index++;
                }
                if (kind is "Mana.Code.Networking.ServerRpcAttribute" or "Mana.Code.Networking.ClientRpcAttribute" or "Mana.Code.Networking.MulticastRpcAttribute"
                    && symbol is IMethodSymbol method)
                {
                    var args = method.Parameters;
                    if (!method.ReturnsVoid || args.Length == 0 || args[0].Type.SpecialType != SpecialType.System_Byte
                        || args.Any(p => Codec(p.Type) == "" || p.RefKind != RefKind.None) || rpc >= 256)
                    {
                        Error(symbol, "RPC handlers must return void and take byte sender followed by supported values.");
                        return;
                    }
                    var route = attribute.AttributeClass!.Name.Replace("RpcAttribute", "");
                    var send = args.Skip(1).Select(p => $"{p.Type} @{p.Name}").ToList();
                    var target = "0";
                    if (route == "Client")
                    {
                        send.Insert(0, "byte destination");
                        target = "destination";
                    }
                    members.AppendLine($"public void Send{name}({string.Join(", ", send)}) => InvokeNet({rpc}, {target}, __w => {{");
                    register.AppendLine($"Rpc(\"{name}({string.Join(",", args.Select(p => p.Type))})\", ManaRpcRoute.{route}, (__from, __r) => {{");
                    var read = new List<string> { "__from" };
                    foreach (var p in args.Skip(1))
                    {
                        members.AppendLine($"__w.Write{Codec(p.Type)}(({WireType(p.Type)})@{p.Name});");
                        register.AppendLine($"var __a{p.Ordinal} = ({p.Type})__r.Read{Codec(p.Type)}();");
                        read.Add($"__a{p.Ordinal}");
                    }
                    members.AppendLine("});");
                    register.AppendLine($"return () => {name}({string.Join(", ", read)}); }});");
                    rpc++;
                }
            }
        }
        if (index + rpc == 0)
        {
            return;
        }
        var ns = "";
        if (!type.ContainingNamespace.IsGlobalNamespace)
        {
            ns = $"namespace {type.ContainingNamespace};";
        }
        output.AddSource($"{type}.net.g.cs", $$"""
            #nullable enable
            using Mana.Code.Networking;
            {{ns}}
            partial class {{type.Name}}
            {
                {{members}}
                protected override void DefineNetwork()
                {
                    {{register}}
                }
            }
            """);

        void Error(ISymbol member, string message)
        {
            output.ReportDiagnostic(Diagnostic.Create(new DiagnosticDescriptor("MANA001", "Invalid network member",
                "{0}", "Networking", DiagnosticSeverity.Error, true), member.Locations.FirstOrDefault(), message));
        }
    }

    private static string WireType(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            return "int";
        }
        return type.ToDisplayString();
    }
}
