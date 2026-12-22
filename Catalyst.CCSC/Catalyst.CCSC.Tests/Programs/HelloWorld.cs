using CCSC;

internal static class HelloWorld {

    [NativeImport("puts")]
    private static extern int Puts(byte* text);

    [NativeExport("main")]
    internal static int Main() {
        byte* message = stackalloc byte[] {
            (byte)'H', (byte)'e', (byte)'l', (byte)'l', (byte)'o', (byte)',', (byte)' ',
            (byte)'w', (byte)'o', (byte)'r', (byte)'l', (byte)'d', (byte)'!', 0
        };
        Puts(message);
        return 0;
    }

}
