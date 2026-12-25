namespace Shared;

public sealed class SecondCaller
{
    public void Call() =>
        Target.Run();
}
