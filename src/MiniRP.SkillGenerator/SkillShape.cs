using Microsoft.CodeAnalysis;
using System.Text.Json.Nodes;
using MiniRP.Core;
using static MiniRP.SkillGenerator.SkillGenerator;

namespace MiniRP.SkillGenerator;

// Build schema, reader and writer together, including nested arrays and records.
internal sealed record SkillShape(JsonObject Schema, Func<string, string> Read, Func<string, string> Write, SkillType Type)
{
    internal string Codec() => $"new({Quote(Schema.ToJsonString())}, static node => {Read("node")}, static value => {Write("value")})";

    internal static SkillShape Create(ITypeSymbol type, int depth = 0)
    {
        if (depth > 12 || type.NullableAnnotation == NullableAnnotation.Annotated)
            throw new InvalidDataException($"Unsupported recursive, deeply nested or nullable root type: {type}.");
        var format = TypeName(type) switch
        {
            "global::MiniRP.Core.AssetURL" => "asset",
            "global::MiniRP.Core.PathURL" => "path",
            "global::MiniRP.Core.ContainerURL" => "container",
            "global::MiniRP.Core.WebURL" => "web",
            "global::MiniRP.Core.SkillURL" => "skill",
            "global::MiniRP.Core.FlowArgument" => "flow-argument",
            "global::MiniRP.Core.SkillBlob" => "blob",
            "global::MiniRP.Core.SkillBuffer" => "buffer",
            _ when type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte } => "bytes",
            _ => null
        };
        if (format is "asset" or "path" or "container" or "web" or "skill")
            return new(new() { ["type"] = "object", ["format"] = "typed-url", ["kind"] = format },
                n => $"new {TypeName(type)}(SkillUrlValue.Read({n}, {Quote(format)}))",
                v => $"SkillUrlValue.Write({v}.Value, {Quote(format)})", SkillType.Reference(SkillSdkTypeIds.TypedURL, new SkillType(Quote(format))));
        if (format == "flow-argument")
            return new(new() { ["type"] = "string", ["format"] = format },
                n => $"new {TypeName(type)}({n}.GetValue<string>())", v => $"JsonValue.Create({v}.Value)!", new("AsyncIterable<unknown>"));
        if (format is not null)
        {
            string Decode(string node)
            {
                var data = $"Convert.FromBase64String({node}[\"base64\"]!.GetValue<string>())";
                return format switch
                {
                    "blob" => $"new SkillBlob({data}, {node}[\"type\"]!.GetValue<string>())",
                    "buffer" => $"new SkillBuffer({data})",
                    _ => data
                };
            }
            string Encode(string value)
            {
                var data = format == "bytes" ? value : $"{value}.Bytes";
                var mime = format == "blob" ? $", [\"type\"] = {value}.Type" : "";
                return $"new JsonObject {{ [\"$minirpBinary\"] = {Quote(format)}, [\"base64\"] = Convert.ToBase64String({data}){mime} }}";
            }
            return new(new() { ["type"] = "object", ["format"] = format }, Decode, Encode,
                new(format switch { "bytes" => "Uint8Array", "blob" => "Blob", _ => "ArrayBuffer" }));
        }
        var primitive = type.SpecialType switch
        {
            SpecialType.System_String => "string",
            SpecialType.System_Boolean => "boolean",
            SpecialType.System_Double => "number",
            SpecialType.System_Int32 or SpecialType.System_Int64 => "integer",
            _ => null
        };
        if (primitive is not null)
            return new(new() { ["type"] = primitive }, n => $"{n}.GetValue<{TypeName(type)}>()",
                v => $"JsonValue.Create({v})!", new(primitive == "integer" ? "number" : primitive));
        if (type is IArrayTypeSymbol { Rank: 1 } array)
        {
            var item = Create(array.ElementType, depth + 1);
            var i = "item" + depth;
            return new(new() { ["type"] = "array", ["items"] = item.Schema },
                n => $"{n}.AsArray().Select({i} => {item.Read(i + "!")}).ToArray()",
                v => $"new JsonArray({v}.Select({i} => (JsonNode){item.Write(i)}).ToArray())",
                new($"Array<{item.Type.Name}>", null, item.Type));
        }
        if (type is not INamedTypeSymbol { IsRecord: true, IsReferenceType: true, Arity: 0 } record)
            throw new InvalidDataException($"Use a sealed positional record, array, bool, int, double or string instead of {type}.");
        return record.IsAbstract ? Union(record, depth) : Object(record, depth, null, null);
    }

    private static SkillShape Object(INamedTypeSymbol record, int depth, string? tag, string? literal)
    {
        var ctors = record.InstanceConstructors.Where(c => c.DeclaredAccessibility is Accessibility.Internal or Accessibility.Public).ToArray();
        if (!record.IsSealed || ctors.Length != 1)
            throw new InvalidDataException($"Expected a sealed positional record with one accessible constructor: {record}.");
        var properties = new JsonObject();
        var required = new JsonArray();
        var fields = new List<(string Key, string Property, SkillShape Shape, bool Optional)>();
        var publicFields = new List<(string, SkillType, bool)>();
        if (tag is not null)
        {
            properties[tag] = new JsonObject { ["type"] = "string", ["const"] = literal };
            required.Add(tag);
            publicFields.Add((tag, new(Quote(literal!)), false));
        }
        foreach (var parameter in ctors[0].Parameters)
        {
            var name = Camel(parameter.Name);
            if (!MiniRP.Core.SkillNaming.Field(name) || properties.ContainsKey(name) ||
                record.GetMembers(parameter.Name).FirstOrDefault() is not IPropertySymbol { DeclaredAccessibility: Accessibility.Public } property ||
                !SymbolEqualityComparer.IncludeNullability.Equals(parameter.Type, property.Type))
                throw new InvalidDataException($"Expected a distinct positional record field: {parameter.Name}.");
            var optional = parameter.Type.NullableAnnotation == NullableAnnotation.Annotated;
            var underlying = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
                TypeArguments: [var argument] } ? argument : parameter.Type;
            var shape = Create(underlying.WithNullableAnnotation(NullableAnnotation.NotAnnotated), depth + 1);
            fields.Add((Quote(name), "@" + parameter.Name, shape, optional));
            publicFields.Add((name, shape.Type, optional));
            properties[name] = shape.Schema;
            if (!optional) required.Add(name);
        }
        if (record.GetMembers().OfType<IPropertySymbol>().Any(p => !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
            !fields.Any(f => f.Property == "@" + p.Name)))
            throw new InvalidDataException($"Declare all public record fields in its constructor: {record}.");

        string Read(string node)
        {
            var args = fields.Select(f =>
            {
                var n = $"{node}[{f.Key}]";
                var read = f.Shape.Read(n + "!");
                return f.Optional ? $"{n} is null ? null : {read}" : read;
            });
            return $"new {TypeName(record)}({string.Join(", ", args)})";
        }

        string Write(string value)
        {
            var args = fields.Select(f =>
            {
                var v = $"{value}.{f.Property}";
                var write = f.Shape.Write(v);
                return $"[{f.Key}] = " + (f.Optional ? $"{v} is null ? null : {write}" : write);
            }).ToList();
            if (tag is not null) args.Add($"[{Quote(tag)}] = {Quote(literal!)}");
            var obj = $"new JsonObject {{ {string.Join(", ", args)} }}";
            return fields.Any(f => f.Optional) ? $"NativeSkillContract.OmitAbsent({obj})" : obj;
        }
        return new(new() { ["type"] = "object", ["properties"] = properties, ["required"] = required,
            ["additionalProperties"] = false }, Read, Write, SkillType.Record(record, publicFields));
    }

    private static SkillShape Union(INamedTypeSymbol record, int depth)
    {
        var variants = record.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == "MiniRP.Core.VariantAttribute").ToArray();
        if (variants.Length is < 2 or > 32)
            throw new InvalidDataException($"Declare 2–32 [Variant] records for {record}.");
        var names = new HashSet<string>();
        var tags = new HashSet<string>();
        var branches = new List<(string Type, SkillShape Shape, string? Tag)>();
        var field = variants[0].ConstructorArguments[1].Value as string;
        foreach (var attr in variants)
        {
            var args = attr.ConstructorArguments;
            var literal = args[2].Value as string;
            if (args[0].Value is not INamedTypeSymbol child || !SymbolEqualityComparer.Default.Equals(child.BaseType, record) ||
                !names.Add(TypeName(child)) || field != args[1].Value as string ||
                (field is null ? literal is not null : !MiniRP.Core.SkillNaming.Field(field) || literal is null || !tags.Add(literal)))
                throw new InvalidDataException($"Expected distinct direct subtypes with consistent, unique literal tags: {record}.");
            branches.Add((TypeName(child), Object(child, depth + 1, field, literal), literal));
        }
        var tests = new List<Func<string, string>>();
        var writers = new List<string>();
        foreach (var (type, shape, tag) in branches)
        {
            Func<string, string> test;
            if (field is not null) test = n => $"{n}[{Quote(field)}]!.GetValue<string>() == {Quote(tag!)}";
            else
            {
                var key = shape.Schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).FirstOrDefault(
                    k => branches.All(b => b.Type == type || !b.Shape.Schema["properties"]!.AsObject().ContainsKey(k)));
                if (key is null) throw new InvalidDataException($"Each variant of {record} needs a unique required field or literal tag.");
                test = n => $"{n}.AsObject().ContainsKey({Quote(key)})";
            }
            tests.Add(n => $"{test(n)} ? ({TypeName(record)}){shape.Read(n)} : ");
            var v = "variant" + depth;
            writers.Add($"{type} {v} => {shape.Write(v)}");
        }
        return new(new() { ["type"] = "object", ["oneOf"] = new JsonArray(branches.Select(b => (JsonNode)b.Shape.Schema).ToArray()) },
            n => "(" + string.Concat(tests.Select(test => test(n))) + "throw new ArgumentException())",
            v => $"{v} switch {{ {string.Join(", ", writers)}, _ => throw new ArgumentException() }}",
            SkillType.Union(record, branches.Select(branch => branch.Shape.Type).ToArray()));
    }
}
