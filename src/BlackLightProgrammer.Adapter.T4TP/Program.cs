using BlackLightProgrammer.Adapter.T4TP.OnPrem;

var runnerExitCode = T4tpAssemblyRunner.RunIfRequested(args);
if (runnerExitCode.HasValue)
{
    return runnerExitCode.Value;
}

Console.SetOut(Console.Error);
return 0;
