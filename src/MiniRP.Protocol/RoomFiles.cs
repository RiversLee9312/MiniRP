namespace MiniRP.Protocol;

// The desktop host restores selections before the NativeAOT engine is ready.
public static class RoomFiles
{
    public static bool Exists(string jsonPath) =>
        File.Exists(Path.ChangeExtension(jsonPath, ".library")) || File.Exists(jsonPath);
}
