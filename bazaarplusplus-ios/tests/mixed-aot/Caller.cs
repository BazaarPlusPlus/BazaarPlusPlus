using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

public interface IAction { int Step(); }
public struct OtherStruct : IAction { public int Step() { return -1; } }
public struct ExcludedStateMachine : IAction {
    public int State;
    public int Step() { return State + 1; }
}
public static class Caller {
    static string _capturedFive;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Dispatch(IAction action) { return action.Step(); }
    public static void ThrowManaged() { throw new ArgumentException(); }

    public static unsafe int Run() {
        if (Dispatch(new OtherStruct()) != -1) return 1;
        if (Dispatch(new ExcludedStateMachine { State = 41 }) != 42) return 2;
        try { Native.Fail(); return 3; } catch (InvalidOperationException) {}
        try { Native.Callback(); return 4; } catch (ArgumentException) {}
        if (sizeof(Payload) != 16 || Marshal.SizeOf(typeof(Payload)) != 24) return 5;
        var input = new Payload { A = 0x123456789abcdef, B = 1234567, C = true, D = false };
        var output = Native.Echo(input);
        if (output.A != input.A + 1 || output.B != -input.B || output.C || !output.D) return 6;
        CallFiveObjectsFromInterp("a", "b", "c", "d", "e");
        if (_capturedFive != "a:b:c:d:e") return 7;
        return 0;
    }

    // Matches static void(object, object, object, object, object), the same shape as
    // mscorlib's vararg Console.Write(string, object, object, object, object, __arglist).
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AotFiveObjects(object a, object b, object c, object d, object e) {
        _capturedFive = string.Concat(a, ":", b, ":", c, ":", d, ":", e);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CallFiveObjectsFromInterp(object a, object b, object c, object d, object e) {
        AotFiveObjects(a, b, c, d, e);
    }
}
