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
        return 0;
    }
}
