using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Portable single-document libraries for development and import tools.</summary>
public static class LibraryDocument
{
    public static byte[] Encode(string store, JsonObject document) => LibraryDb.Document(store, document);
    public static JsonObject Decode(string store, byte[] bytes) => LibraryDb.ReadDocument(store, bytes);
}
