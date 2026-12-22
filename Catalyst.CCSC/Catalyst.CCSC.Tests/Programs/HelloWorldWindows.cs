using CCSC;

internal static class HelloWorldWindows {

    [NativeImport("GetStdHandle")]
    private static extern void* GetStdHandle(int standardHandle);

    [NativeImport("WriteFile")]
    private static extern int WriteFile(void* handle, byte* buffer, uint length, out uint written, void* overlapped);

    [NativeImport("ExitProcess")]
    private static extern void ExitProcess(uint code);

    [NativeExport("start")]
    internal static void Start() {
        byte* message = stackalloc byte[] {
            (byte)'H', (byte)'e', (byte)'l', (byte)'l', (byte)'o', (byte)',', (byte)' ',
            (byte)'w', (byte)'o', (byte)'r', (byte)'l', (byte)'d', (byte)'!', 13, 10
        };
        int ok = WriteFile(GetStdHandle(-11), message, 15, out uint written, null);
        ExitProcess(ok != 0 && written == 15 ? 0u : 1u);
    }

}
