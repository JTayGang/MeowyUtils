using System;

namespace NativeTentacleTests;

static class Program
{
    static int Main(string[] args)
    {
        string only = args.Length > 0 ? args[0] : "all";
        if (only is "all" or "pure") PureTests.Run();
        if (only is "all" or "overlay") OverlayTests.Run(args.Length > 1 ? args[1] : ".");
        if (only is "all" or "lab") LabTests.Run();
        if (only is "all" or "limbs") LimbTargetTests.Run();
        if (only is "all" or "wrap") WrapSolverTests.Run();
        if (only is "all" or "coiltarget") CoilPullTargetTests.Run();
        if (only is "all" or "posefeedback") PoseFeedbackTests.Run();
        if (only is "all" or "ik") LimbIkMathTests.Run();
        if (only is "all" or "rig") RigTests.Run();
        if (only is "all" or "suspend") SuspensionTests.Run();
        if (only is "all" or "retarget") RetargetTests.Run();
        if (only is "all" or "skin") SkinWrapTests.Run();
        if (only is "all" or "hold") HoldControllerTests.Run();
        if (only is "all" or "pose") PoseTests.Run();
        if (only is "all" or "driver") DriverTests.Run();
        if (only is "all" or "render") RenderMathTests.Run();
        Console.WriteLine($"\n{T.Pass} passed, {T.Fail} failed");
        return T.Fail == 0 ? 0 : 1;
    }
}
