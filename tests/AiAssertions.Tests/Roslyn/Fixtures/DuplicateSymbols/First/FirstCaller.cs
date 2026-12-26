namespace Shared;

public sealed class FirstCaller
{
    public void Call() =>
        Target.Run();
}
