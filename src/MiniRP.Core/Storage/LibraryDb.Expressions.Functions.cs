using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    private static string FoldQueryText(string text) => Fold(text).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static unsafe void RegisterQueryFunctions(MemoryDb connection) => connection.RegisterLibraryFunctions(
        &QueryKey, &QueryText, &QueryCosine);

    private static string? ReadSqlText(nint value)
    {
        if (SqlValueType(value) == 5) return null;
        return Marshal.PtrToStringUTF8(SqlValueText(value), SqlValueBytes(value));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void QueryKey(nint context, int argc, nint* args)
    {
        try
        {
            if (ReadSqlText(args[0]) is { } value)
                SqlResultText(context, Key(JsonNode.Parse(value)), -1, -1);
        }
        catch (ArgumentException) { } // A field may be present without holding a valid key.
        catch (Exception error) { SqlResultError(context, error.Message, -1); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void QueryText(nint context, int argc, nint* args)
    {
        try
        {
            if (ReadSqlText(args[0]) is not { } value || ReadSqlText(args[1]) is not { Length: > 0 } phrase)
            {
                SqlResultFloat(context, 0);
                return;
            }
            var node = JsonNode.Parse(value);
            string body;
            if (SqlValueInt(args[2]) != 0)
            {
                var text = new StringBuilder();
                Text(node, text);
                body = text.ToString();
            }
            else body = node is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : "";
            SqlResultFloat(context, FoldQueryText(body).Contains(phrase, StringComparison.Ordinal) ? 1 : 0);
        }
        catch (Exception error) { SqlResultError(context, error.Message, -1); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void QueryCosine(nint context, int argc, nint* args)
    {
        try
        {
            const int blob = 4;
            const int @null = 5;
            var leftType = SqlValueType(args[0]);
            var rightType = SqlValueType(args[1]);
            if (leftType == @null || rightType == @null) return;
            var indexed = SqlValueInt(args[2]) != 0;
            var left = indexed ? null : JsonNode.Parse(ReadSqlText(args[0])!);
            var right = rightType == blob ? null : JsonNode.Parse(ReadSqlText(args[1])!);
            if (!indexed && left is null || rightType != blob && right is null) return;

            var query = rightType == blob
                ? MemoryMarshal.Cast<byte, float>(ReadSqlBytes(args[1]))
                : NormalizeVector(right).AsSpan();
            var score = indexed ? IndexedDot(query, ReadSqlBytes(args[0]), leftType == blob)
                : Dot(query, NormalizeVector(left, query.Length));
            SqlResultFloat(context, score);
        }
        catch (Exception error) { SqlResultError(context, error.Message, -1); }
    }

    private static unsafe ReadOnlySpan<byte> ReadSqlBytes(nint value)
    {
        var pointer = SqlValueBlob(value);
        return new ReadOnlySpan<byte>((void*)pointer, SqlValueBytes(value));
    }

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_value_type")]
    private static partial int SqlValueType(nint value);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_value_int")]
    private static partial int SqlValueInt(nint value);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_value_text")]
    private static partial nint SqlValueText(nint value);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_value_bytes")]
    private static partial int SqlValueBytes(nint value);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_value_blob")]
    private static partial nint SqlValueBlob(nint value);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_result_double")]
    private static partial void SqlResultFloat(nint context, double value);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_result_text", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void SqlResultText(nint context, string value, int length, nint destructor);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_result_error", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void SqlResultError(nint context, string message, int length);
}
