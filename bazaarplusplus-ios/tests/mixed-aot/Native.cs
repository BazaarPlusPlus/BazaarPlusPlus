using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential)]
public struct Payload {
    public long A;
    public int B;
    public bool C, D;
}

public static class Native {
    [MethodImpl(MethodImplOptions.InternalCall)]
    public static extern Payload Echo(Payload value);
    [MethodImpl(MethodImplOptions.InternalCall)]
    public static extern void Fail();
    [MethodImpl(MethodImplOptions.InternalCall)]
    public static extern void Callback();
}
